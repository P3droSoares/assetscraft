using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Library;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sessions;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>A type chip of the library: "Mapas 17".</summary>
public sealed partial class LibraryKindChip(LibraryKind? kind, string label) : ObservableObject
{
    public LibraryKind? Kind { get; } = kind;
    public string Label { get; } = label;
    [ObservableProperty] private int _count;
    public string Text => Count > 0 || Kind is null ? $"{Label}  {Count}" : Label;
    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(Text));
}

/// <summary>A line of the library list: a type header, a collapsible group, an item, a conversation of an item, a draft.</summary>
public abstract class LibraryRow : ObservableObject;

public sealed class LibraryHeaderRow(string text, int count) : LibraryRow
{
    public string Text { get; } = text;
    public string CountText { get; } = count.ToString();
}

public sealed partial class LibraryGroupRow(LibraryViewModel owner, string key, string text, int count) : LibraryRow
{
    public string Key { get; } = key;
    public string Text { get; } = text;
    public string CountText { get; } = count.ToString();
    [ObservableProperty] private bool _isExpanded;
    public string Chevron => IsExpanded ? "▾" : "▸";
    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Chevron));

    [RelayCommand]
    private void Toggle() => owner.ToggleGroup(this);
}

public sealed partial class LibraryEntryRow : LibraryRow
{
    private readonly LibraryViewModel _owner;
    private IImage? _thumb;
    private bool _thumbLoaded;
    private IImage? _preview;
    private bool _previewLoaded;

    public LibraryEntryRow(LibraryViewModel owner, LibraryEntry entry, IReadOnlyList<ConversationItem> conversations, bool indent)
    {
        _owner = owner;
        Entry = entry;
        Conversations = conversations;
        Indent = indent ? new Thickness(14, 0, 0, 0) : new Thickness(0);
    }

    public LibraryEntry Entry { get; }
    public IReadOnlyList<ConversationItem> Conversations { get; }
    public Thickness Indent { get; }
    public string Name => Entry.Name;
    public string Detail => Entry.Detail;
    public bool HasConversations => Conversations.Count > 0;
    public string ConversationsText => Conversations.Count == 1 ? "1 conversa" : $"{Conversations.Count} conversas";

    /// <summary>
    /// Sprite: the region cut from its atlas; image: a small decode; map: its preview shrunk; others: none (an icon shows).
    /// </summary>
    public IImage? Thumb
    {
        get
        {
            if (_thumbLoaded) return _thumb;
            _thumbLoaded = true;
            _thumb = Entry.Kind == LibraryKind.Map ? LibraryViewModel.Shrink(Preview as Bitmap, 64) : _owner.ThumbFor(Entry);
            return _thumb;
        }
    }

    public bool HasThumb => Thumb is not null;
    public bool HasNoThumb => !HasThumb;

    /// <summary>
    /// The big picture on hover: the sprite (scaled up crisp), the image, or the map rendered (newest render of its
    /// conversation, else its XML tile layers drawn small). Null when there is nothing to show.
    /// </summary>
    public IImage? Preview
    {
        get
        {
            if (_previewLoaded) return _preview;
            _previewLoaded = true;
            _preview = _owner.PreviewFor(this);
            return _preview;
        }
    }

    public bool HasPreview => Preview is not null;

    /// <summary>Two letters for the type when there is no picture.</summary>
    public string Glyph => Entry.Kind switch
    {
        LibraryKind.Map => "▦",
        LibraryKind.Music => "♫",
        LibraryKind.Sfx => "♪",
        LibraryKind.Font => "Aa",
        LibraryKind.Dialogue => "❝",
        LibraryKind.Data => "{ }",
        _ => "▣",
    };

    public IBrush GlyphColor => new SolidColorBrush(Color.Parse(Entry.Kind switch
    {
        LibraryKind.Map => "#248A3D",
        LibraryKind.Music => "#8944AB",
        LibraryKind.Sfx => "#B25000",
        LibraryKind.Font => "#0066CC",
        LibraryKind.Dialogue => "#C2185B",
        LibraryKind.Data => "#6E6E73",
        _ => "#A07A2C",
    }));

    public string OpenLabel => _owner.OpenLabelFor(this);

    [RelayCommand] private Task Open() => _owner.ActivateAsync(this);
    [RelayCommand] private Task NewConversation() => _owner.NewConversationAsync(this);
    [RelayCommand] private void OpenFile() => _owner.OpenFile(this);
    [RelayCommand] private void ShowInFolder() => _owner.ShowInFolder(this);
}

/// <summary>An AssetsCraft conversation shown under the game item it belongs to.</summary>
public sealed partial class LibraryConversationRow(LibraryViewModel owner, ConversationItem conversation, string kindLabel) : LibraryRow
{
    public ConversationItem Conversation { get; } = conversation;
    public string Name => Conversation.Name;
    public string Detail => $"{kindLabel} · {Conversation.Project.UpdatedAt:dd/MM HH:mm}";

    [RelayCommand] private void Open() => owner.OpenConversation(Conversation);
}

/// <summary>A conversation not tied to any item of the game yet (new asset still being made…).</summary>
public sealed partial class LibraryDraftRow(LibraryViewModel owner, AssetItem asset) : LibraryRow
{
    public AssetItem Asset { get; } = asset;

    [RelayCommand] private void Open() => owner.OpenDraft(Asset);
}

/// <summary>
/// Biblioteca: the linked game's content (Content/), by type: maps, atlas sprites, images, music, sound effects,
/// fonts, dialogues, data. Each item opens its editor (map → its map conversation, sprite → pixel editor of a
/// conversation seeded with it, text → editor, audio → system player) and lists the AssetsCraft conversations that
/// made or edit it. Conversations not tied to any item are listed as drafts.
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private const int GroupThreshold = 12;
    private readonly MainWindowViewModel _owner;
    private readonly Dictionary<string, Bitmap?> _textures = [];
    private readonly HashSet<string> _expanded = [];
    private List<LibraryEntry> _entries = [];
    private Dictionary<string, List<ConversationItem>> _links = [];
    private string? _scannedGameId;
    private int _scanToken;

    public LibraryViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        Chips.Add(new LibraryKindChip(null, "Tudo"));
        foreach (var k in Enum.GetValues<LibraryKind>()) Chips.Add(new LibraryKindChip(k, GameLibrary.KindLabel(k)));
        _selectedChip = Chips[0];
    }

    public ObservableCollection<LibraryKindChip> Chips { get; } = [];
    public ObservableCollection<LibraryRow> Rows { get; } = [];

    [ObservableProperty] private LibraryKindChip _selectedChip;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private LibraryRow? _selectedRow;

    partial void OnSelectedChipChanged(LibraryKindChip value) => Rebuild();
    partial void OnFilterChanged(string value) => Rebuild();

    partial void OnSelectedRowChanged(LibraryRow? value)
    {
        if (_rebuilding) return;
        switch (value)
        {
            case LibraryEntryRow e: _ = ActivateAsync(e); break;
            case LibraryConversationRow c: OpenConversation(c.Conversation); break;
            case LibraryDraftRow d: OpenDraft(d.Asset); break;
            case LibraryGroupRow g:
                ToggleGroup(g);
                SelectedRow = null;
                break;
            case LibraryHeaderRow:
                SelectedRow = null;
                break;
        }
    }

    // ------------------------------------------------------------------ scan

    /// <summary>Scans the game's Content again (new game linked, files changed, "Atualizar").</summary>
    [RelayCommand]
    public async Task Refresh()
    {
        if (_owner.ActiveGame is not { } game)
        {
            _entries = [];
            _links = [];
            _scannedGameId = null;
            Rebuild();
            return;
        }
        var token = ++_scanToken;
        IsScanning = true;
        try
        {
            var conversations = _owner.LibraryConversations(game.Id).ToList();
            var (entries, links) = await Task.Run(() =>
            {
                var list = GameLibrary.Scan(game);
                var map = new Dictionary<string, List<ConversationItem>>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in conversations)
                    foreach (var key in LibraryLinks.KeysOf(c.Project, game))
                        (map.TryGetValue(key, out var l) ? l : map[key] = []).Add(c);
                return (list, map);
            });
            if (token != _scanToken) return;
            if (_scannedGameId != game.Id) DropTextures();
            _scannedGameId = game.Id;
            _entries = entries;
            _links = links;
            foreach (var chip in Chips) chip.Count = chip.Kind is { } k ? entries.Count(e => e.Kind == k) : entries.Count;
            Status = entries.Count == 0 ? $"Nada em {game.ContentRoot}" : "";
            Rebuild();
        }
        catch (Exception ex)
        {
            Status = "Não foi possível ler o conteúdo do jogo: " + ex.Message;
        }
        finally
        {
            if (token == _scanToken) IsScanning = false;
        }
    }

    /// <summary>Conversations changed (created, renamed, sent): relink without rescanning the game unless it changed.</summary>
    public void OnConversationsChanged()
    {
        if (_owner.ActiveGame?.Id != _scannedGameId || _entries.Count == 0) _ = Refresh();
        else _ = RelinkAsync();
    }

    private async Task RelinkAsync()
    {
        if (_owner.ActiveGame is not { } game) return;
        var conversations = _owner.LibraryConversations(game.Id).ToList();
        var links = await Task.Run(() =>
        {
            var map = new Dictionary<string, List<ConversationItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in conversations)
                foreach (var key in LibraryLinks.KeysOf(c.Project, game))
                    (map.TryGetValue(key, out var l) ? l : map[key] = []).Add(c);
            return map;
        });
        _links = links;
        Rebuild();
    }

    // ------------------------------------------------------------------ rows

    public void ToggleGroup(LibraryGroupRow group)
    {
        if (!_expanded.Remove(group.Key)) _expanded.Add(group.Key);
        Rebuild();
    }

    private void Rebuild()
    {
        var keep = SelectedRow is LibraryEntryRow ke ? ke.Entry.Key : null;
        var filter = Filter.Trim();
        var searching = filter.Length > 0;
        bool Match(LibraryEntry e) => !searching
            || e.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || e.Key.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || e.Group.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
        var rows = new List<LibraryRow>();
        LibraryRow? reselect = null;

        foreach (var byKind in _entries.Where(e => SelectedChip.Kind is not { } k || e.Kind == k).Where(Match).GroupBy(e => e.Kind))
        {
            var list = byKind.ToList();
            rows.Add(new LibraryHeaderRow(GameLibrary.KindLabel(byKind.Key), list.Count));
            var groups = list.GroupBy(e => e.Group).ToList();
            var useGroups = groups.Count > 1 && list.Count > GroupThreshold;
            foreach (var g in groups)
            {
                var key = byKind.Key + ":" + g.Key;
                var open = !useGroups || searching || _expanded.Contains(key);
                if (useGroups) rows.Add(new LibraryGroupRow(this, key, g.Key, g.Count()) { IsExpanded = open });
                if (!open) continue;
                foreach (var e in g)
                {
                    var convs = _links.TryGetValue(e.Key, out var l) ? (IReadOnlyList<ConversationItem>)l.OrderByDescending(c => c.Project.UpdatedAt).ToList() : [];
                    var row = new LibraryEntryRow(this, e, convs, useGroups);
                    rows.Add(row);
                    if (e.Key == keep) reselect = row;
                    foreach (var c in convs) rows.Add(new LibraryConversationRow(this, c, KindLabel(c.Project.Kind)));
                }
            }
        }

        // conversations that belong to no item of the game (yet)
        if (SelectedChip.Kind is null && _owner.ActiveGame is { } game)
        {
            var linked = _links.Values.SelectMany(l => l).Select(c => c.Project.Id).ToHashSet();
            var drafts = _owner.LibraryDrafts(game.Id)
                .Where(a => !a.Conversations.Any(c => linked.Contains(c.Project.Id)))
                .Where(a => !searching || a.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(a => a.UpdatedAt)
                .ToList();
            if (drafts.Count > 0)
            {
                rows.Add(new LibraryHeaderRow("Rascunhos (sem item no jogo)", drafts.Count));
                rows.AddRange(drafts.Select(a => new LibraryDraftRow(this, a)));
            }
        }

        _rebuilding = true;
        try
        {
            Rows.Clear();
            foreach (var r in rows) Rows.Add(r);
            SelectedRow = reselect;
        }
        finally { _rebuilding = false; }
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool _rebuilding;
    public bool IsEmpty => Rows.Count == 0;

    private static string KindLabel(AssetKind kind) => kind switch
    {
        AssetKind.Map => "Mapa",
        AssetKind.Dev => "Desenvolvimento",
        AssetKind.Animation => "Animação",
        AssetKind.Tile => "Tile",
        _ => "Sprite",
    };

    // ------------------------------------------------------------------ thumbnails

    internal IImage? ThumbFor(LibraryEntry e)
    {
        try
        {
            if (e.Region is { } r && Texture(r.Texture) is { } tex)
            {
                var rect = new PixelRect(r.X, r.Y, r.W, r.H);
                if (rect.Right > tex.PixelSize.Width || rect.Bottom > tex.PixelSize.Height) return null;
                return new CroppedBitmap(tex, rect);
            }
            if (e.Kind == LibraryKind.Image && Path.GetExtension(e.FullPath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp"
                && new FileInfo(e.FullPath).Length < 40_000_000)
            {
                using var s = File.OpenRead(e.FullPath);
                return Bitmap.DecodeToWidth(s, 64, BitmapInterpolationMode.None);
            }
        }
        catch (Exception) { }
        return null;
    }

    // ------------------------------------------------------------------ previews

    private const int PreviewWidth = 320, PreviewHeight = 240;

    internal IImage? PreviewFor(LibraryEntryRow row)
    {
        var e = row.Entry;
        try
        {
            switch (e.Kind)
            {
                case LibraryKind.Sprite:
                    return row.Thumb;
                case LibraryKind.Image when Path.GetExtension(e.FullPath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp"
                                            && new FileInfo(e.FullPath).Length < 40_000_000:
                    return Fit(new Bitmap(e.FullPath));
                case LibraryKind.Map:
                    // the conversation's render has every layer; the XML only the tile layers the game draws
                    var render = row.Conversations
                        .Where(c => c.Project.Kind == AssetKind.Map)
                        .SelectMany(c => ProjectSession.ListSprites(c.Project))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .FirstOrDefault();
                    return render is not null ? Fit(new Bitmap(render.FullName)) : XmlMapPreview(e);
            }
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>Scales the bitmap down (smoothly) to fit the preview box; small ones stay as they are.</summary>
    private static Bitmap Fit(Bitmap source)
    {
        var scale = Math.Min((double)PreviewWidth / source.PixelSize.Width, (double)PreviewHeight / source.PixelSize.Height);
        if (scale >= 1) return source;
        var scaled = source.CreateScaledBitmap(Scaled(source.PixelSize, scale), BitmapInterpolationMode.HighQuality);
        source.Dispose();
        return scaled;
    }

    /// <summary>A copy that fits in max×max (the row thumbnail of a map).</summary>
    internal static Bitmap? Shrink(Bitmap? source, int max)
    {
        if (source is null) return null;
        var scale = Math.Min(1, Math.Min((double)max / source.PixelSize.Width, (double)max / source.PixelSize.Height));
        return source.CreateScaledBitmap(Scaled(source.PixelSize, scale), BitmapInterpolationMode.HighQuality);
    }

    private static PixelSize Scaled(PixelSize size, double scale) =>
        new(Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)));

    /// <summary>
    /// A map in XML (maps/&lt;mapa&gt;.xml): its Tilemap layers (&lt;Tileset region tileWidth tileHeight&gt;texture +
    /// &lt;Tiles&gt; indices, -1 = empty) drawn from bottom to top, small.
    /// </summary>
    private static Bitmap? XmlMapPreview(LibraryEntry e)
    {
        if (!e.FullPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return null;
        var contentRoot = ContentRootOf(e);
        var root = System.Xml.Linq.XDocument.Load(e.FullPath).Root;
        if (root is null || root.Name.LocalName != "Map") return null;
        int Attr(System.Xml.Linq.XElement el, string name) => int.TryParse((string?)el.Attribute(name), out var v) ? v : 0;
        int w = Attr(root, "width") * Attr(root, "tileWidth"), h = Attr(root, "height") * Attr(root, "tileHeight");
        if (w <= 0 || h <= 0) return null;

        var scale = Math.Min(1, Math.Min((double)PreviewWidth / w, (double)PreviewHeight / h));
        var target = new RenderTargetBitmap(Scaled(new PixelSize(w, h), scale));
        var textures = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var ctx = target.CreateDrawingContext();
            using var _ = ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality });
            foreach (var layer in root.Element("Layers")?.Elements("Layer") ?? [])
            {
                var file = Path.Combine(contentRoot, layer.Value.Trim());
                if (!File.Exists(file)) continue;
                var tm = System.Xml.Linq.XDocument.Load(file).Root;
                var ts = tm?.Element("Tileset");
                if (ts is null) continue;
                var texRel = ts.Value.Trim();
                if (!textures.TryGetValue(texRel, out var tex))
                {
                    var texPath = Path.Combine(contentRoot, Path.HasExtension(texRel) ? texRel : texRel + ".png");
                    if (!File.Exists(texPath)) continue;
                    textures[texRel] = tex = new Bitmap(texPath);
                }
                var region = ((string?)ts.Attribute("region") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                int tw = Attr(ts, "tileWidth"), th = Attr(ts, "tileHeight");
                if (region.Length < 4 || tw <= 0 || th <= 0) continue;
                var columns = region[2] / tw;
                var rows = (tm!.Element("Tiles")?.Value ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (var y = 0; y < rows.Length; y++)
                {
                    var cells = rows[y].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    for (var x = 0; x < cells.Length; x++)
                    {
                        if (!int.TryParse(cells[x], out var t) || t < 0) continue;
                        var src = new Rect(region[0] + t % columns * tw, region[1] + t / columns * th, tw, th);
                        ctx.DrawImage(tex, src, new Rect(x * tw * scale, y * th * scale, tw * scale, th * scale));
                    }
                }
            }
        }
        finally
        {
            foreach (var b in textures.Values) b.Dispose();
        }
        return target;
    }

    /// <summary>The game's Content folder of an entry: the folder above "maps/" for a map.</summary>
    private static string ContentRootOf(LibraryEntry e)
    {
        var full = Path.GetFullPath(e.FullPath);
        var rel = e.Key.Replace('/', Path.DirectorySeparatorChar);
        return full.EndsWith(rel, StringComparison.OrdinalIgnoreCase) ? full[..^rel.Length] : Path.GetDirectoryName(Path.GetDirectoryName(full)!)!;
    }

    private Bitmap? Texture(string path)
    {
        if (_textures.TryGetValue(path, out var bmp)) return bmp;
        try { bmp = new Bitmap(path); }
        catch (Exception) { bmp = null; }
        _textures[path] = bmp;
        return bmp;
    }

    private void DropTextures()
    {
        foreach (var b in _textures.Values) b?.Dispose();
        _textures.Clear();
    }

    // ------------------------------------------------------------------ actions

    internal string OpenLabelFor(LibraryEntryRow row) => row.Entry.Kind switch
    {
        LibraryKind.Map => row.HasConversations ? "Abrir no editor de mapa" : "Importar no editor de mapa",
        LibraryKind.Sprite => row.HasConversations ? "Abrir no editor de pixels" : "Editar no editor de pixels",
        LibraryKind.Music or LibraryKind.Sfx => "Tocar",
        _ => "Abrir",
    };

    /// <summary>Click on an item: its editor.</summary>
    public async Task ActivateAsync(LibraryEntryRow row)
    {
        if (_rebuilding) return;
        await _owner.OpenLibraryEntryAsync(row.Entry, row.Conversations);
    }

    public async Task NewConversationAsync(LibraryEntryRow row) => await _owner.NewLibraryConversationAsync(row.Entry);

    public void OpenFile(LibraryEntryRow row) => _owner.OpenLibraryFile(row.Entry);

    public void ShowInFolder(LibraryEntryRow row)
    {
        var dir = Path.GetDirectoryName(row.Entry.FullPath);
        if (dir is not null && Directory.Exists(dir)) ProjectViewModel.OpenWithSystem(dir);
    }

    public void OpenConversation(ConversationItem conversation)
    {
        if (_rebuilding) return;
        _owner.OpenLibraryConversation(conversation);
    }

    public void OpenDraft(AssetItem asset)
    {
        if (_rebuilding) return;
        _owner.SelectedAsset = asset;
    }
}
