using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;
using SkiaSharp;

namespace AssetsCraft.Desktop.ViewModels;

public enum PixelTool { Pencil, Eraser, Fill, Picker, Rect, Line, Select }

/// <summary>A palette swatch of the pixel editor.</summary>
public sealed record PixelSwatch(uint Argb)
{
    public string Hex => PixelEditorDocument.ToHex(Argb);
    public Avalonia.Media.IBrush Brush => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromUInt32(Argb));
}

/// <summary>Rectangle in logical pixels (inclusive x/y, width/height).</summary>
public readonly record struct PixRect(int X, int Y, int W, int H)
{
    public int Right => X + W - 1;
    public int Bottom => Y + H - 1;
    public bool Contains(int x, int y) => x >= X && y >= Y && x <= Right && y <= Bottom;

    public static PixRect FromCorners(int x0, int y0, int x1, int y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0) + 1, Math.Abs(y1 - y0) + 1);
}

/// <summary>
/// Pixel editor tab (sprite/tile creator): edits the chosen version of a sprite, animation or tile conversation
/// pixel by pixel and saves it as the next version (out/&lt;nome&gt;-vN.png + metadata). Works on logical pixels:
/// a version rendered with export scale 3 is edited as 1 pixel = 3×3 block. Claude is told about the hand edit so
/// it syncs the sprite source before its next change.
/// </summary>
public sealed partial class PixelEditorDocument : DocumentViewModel
{
    private static readonly Regex VersionRe = new(@"^(?<base>.+?)-v(?<n>\d+)$", RegexOptions.IgnoreCase);

    private static readonly string[] Endesga32 =
    [
        "be4a2f", "d77643", "ead4aa", "e4a672", "b86f50", "733e39", "3e2731", "a22633",
        "e43b44", "f77622", "feae34", "fee761", "63c74d", "3e8948", "265c42", "193c3e",
        "124e89", "0099db", "2ce8f5", "ffffff", "c0cbdc", "8b9bb4", "5a6988", "3a4466",
        "262b44", "181425", "ff0044", "68386c", "b55088", "f6757a", "e8b796", "c28569",
    ];

    public static readonly int[] BrushSizes = [1, 2, 3, 4];

    private readonly ProjectViewModel _conv;
    private readonly MainWindowViewModel _owner;
    private readonly Stack<Snapshot> _undo = new();
    private readonly Stack<Snapshot> _redo = new();
    private string? _sourcePath;

    // stroke state
    private Snapshot? _strokeStart;
    private bool _strokeSecondary;
    private (int X, int Y) _strokeFrom;
    private (int X, int Y)? _last;
    private bool _moving;
    private uint[]? _moveBuffer;
    private PixRect _moveOrigin;
    private uint[]? _clipboard;
    private int _clipW, _clipH;

    private readonly record struct Snapshot(int W, int H, uint[] Pixels, PixRect? Selection);

    public PixelEditorDocument(ProjectViewModel conv, MainWindowViewModel owner)
    {
        _conv = conv;
        _owner = owner;
        Title = "Editor · " + conv.Project.Name;
        ToolTip = $"Editor de pixels · {conv.Project.Name}";
        var tile = conv.Project.Kind == AssetKind.Tile;
        _newWidth = tile ? 16 : 32;
        _newHeight = tile ? 16 : 32;
        BuildPalette();
        LoadFromConversation();
        _conv.PropertyChanged += OnConvPropertyChanged;
    }

    public override string Key => "pixel:" + _conv.Project.Id;
    public override ProjectViewModel? Conversation => _conv;
    public override string IconData => "M11,1 l4,4 l-9,9 h-4 v-4 z M2,14 h12";

    /// <summary>Raised whenever pixels, size, selection or grids change (the canvas redraws).</summary>
    public event Action? Changed;
    /// <summary>The canvas should fit the image in view.</summary>
    public event Action? FitRequested;

    // ------------------------------------------------------------------ image

    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>Straight-alpha ARGB (0xAARRGGBB), row-major.</summary>
    public uint[] Pixels { get; private set; } = [];
    /// <summary>Sheet pixels per logical pixel (export scale of the version).</summary>
    public int Scale { get; private set; } = 1;
    /// <summary>Frames of the sheet in logical pixels (for the frame grid).</summary>
    public IReadOnlyList<PixRect> Frames { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoImage), nameof(ImageInfo))]
    private bool _hasImage;

    public bool HasNoImage => !HasImage;

    [ObservableProperty] private string _versionLabel = "";

    public string ImageInfo => !HasImage ? "Sem imagem"
        : $"{Width}×{Height} px" + (Scale > 1 ? $" · escala {Scale}x (folha {Width * Scale}×{Height * Scale})" : "") +
          (Frames.Count > 1 ? $" · {Frames.Count} quadros" : "");

    [ObservableProperty] private decimal? _newWidth;
    [ObservableProperty] private decimal? _newHeight;

    // ------------------------------------------------------------------ tools

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPencil), nameof(IsEraser), nameof(IsFill), nameof(IsPicker), nameof(IsRect), nameof(IsLine), nameof(IsSelect), nameof(ToolName))]
    private PixelTool _tool = PixelTool.Pencil;

    public bool IsPencil => Tool == PixelTool.Pencil;
    public bool IsEraser => Tool == PixelTool.Eraser;
    public bool IsFill => Tool == PixelTool.Fill;
    public bool IsPicker => Tool == PixelTool.Picker;
    public bool IsRect => Tool == PixelTool.Rect;
    public bool IsLine => Tool == PixelTool.Line;
    public bool IsSelect => Tool == PixelTool.Select;

    public string ToolName => Tool switch
    {
        PixelTool.Pencil => "Lápis (B)",
        PixelTool.Eraser => "Borracha (E)",
        PixelTool.Fill => "Balde (G)",
        PixelTool.Picker => "Conta-gotas (I)",
        PixelTool.Rect => RectFilled ? "Retângulo cheio (U)" : "Retângulo (U)",
        PixelTool.Line => "Linha (L)",
        _ => "Seleção (M): arraste para selecionar; arraste dentro para mover",
    };

    public IReadOnlyList<int> BrushSizeList => BrushSizes;
    [ObservableProperty] private int _brushSize = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolName))]
    private bool _rectFilled;

    [ObservableProperty] private bool _showPixelGrid = true;
    [ObservableProperty] private bool _showFrameGrid = true;

    /// <summary>Screen pixels per logical pixel (set by the canvas, shown in the toolbar).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    private double _zoom = 8;

    public string ZoomText => $"{Zoom * 100:0}%";

    partial void OnShowPixelGridChanged(bool value) => Changed?.Invoke();
    partial void OnShowFrameGridChanged(bool value) => Changed?.Invoke();

    // ------------------------------------------------------------------ colors

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryBrush), nameof(PrimaryHex))]
    private uint _primary = 0xFF000000;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SecondaryBrush), nameof(SecondaryHex))]
    private uint _secondary = 0x00000000;

    public Avalonia.Media.IBrush PrimaryBrush => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromUInt32(Primary));
    public Avalonia.Media.IBrush SecondaryBrush => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromUInt32(Secondary));
    public string PrimaryHex => ToHex(Primary);
    public string SecondaryHex => ToHex(Secondary);

    /// <summary>Hex typed in the color box: applies to the primary color.</summary>
    [ObservableProperty] private string _hexInput = "#000000";

    partial void OnPrimaryChanged(uint value) => HexInput = ToHex(value);

    partial void OnHexInputChanged(string value)
    {
        if (TryParseHex(value, out var c) && c != Primary) Primary = c;
    }

    public ObservableCollection<PixelSwatch> Palette { get; } = [];
    public ObservableCollection<PixelSwatch> ImageColors { get; } = [];
    public ObservableCollection<PixelSwatch> RecentColors { get; } = [];

    [ObservableProperty] private string _paletteName = "";

    // ------------------------------------------------------------------ selection, hover, status

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectionText))]
    private PixRect? _selection;

    public bool HasSelection => Selection is not null;
    public string SelectionText => Selection is { } s ? $"Seleção {s.X},{s.Y} · {s.W}×{s.H}" : "";

    partial void OnSelectionChanged(PixRect? value) => Changed?.Invoke();

    /// <summary>Cell under the pointer (for the footer and the brush preview).</summary>
    public (int X, int Y)? Hover { get; private set; }

    [ObservableProperty] private string _hoverText = "";
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _statusIsError;
    [ObservableProperty] private bool _isSaving;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    // ------------------------------------------------------------------ load

    private void OnConvPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // following the chosen version while there is nothing unsaved
        if (e.PropertyName == nameof(ProjectViewModel.SelectedSprite) && !IsDirty && !IsSaving
            && _conv.SelectedSprite?.FullPath != _sourcePath)
            LoadFromConversation();
    }

    private void LoadFromConversation()
    {
        if (_conv.SelectedSprite is { } s && File.Exists(s.FullPath))
        {
            try
            {
                Load(s.FullPath);
                return;
            }
            catch (Exception ex)
            {
                SetStatus($"Não abriu {s.Name}: {ex.Message}", true);
            }
        }
        _sourcePath = null;
        HasImage = false;
        VersionLabel = "nova";
        Changed?.Invoke();
    }

    private void Load(string path)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidOperationException("formato não suportado");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bmp = new SKBitmap(info);
        var result = codec.GetPixels(info, bmp.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) throw new InvalidOperationException(result.ToString());
        var sheetW = info.Width;
        var sheetH = info.Height;
        var raw = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bmp.GetPixelSpan()).ToArray();

        var (scale, frames) = ReadMeta(path, sheetW, sheetH);
        Scale = scale;
        Width = sheetW / scale;
        Height = sheetH / scale;
        var px = new uint[Width * Height];
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                px[y * Width + x] = Clean(raw[y * scale * sheetW + x * scale]);
        Pixels = px;
        Frames = frames;
        _sourcePath = path;
        VersionLabel = ProjectViewModel.VersionOf(Path.GetFileName(path));
        _undo.Clear();
        _redo.Clear();
        Selection = null;
        IsDirty = false;
        HasImage = true;
        OnPropertyChanged(nameof(ImageInfo));
        RefreshImageColors();
        NotifyHistory();
        Changed?.Invoke();
        FitRequested?.Invoke();
        SetStatus($"Aberta {Path.GetFileName(path)}", false);
    }

    /// <summary>Fully transparent pixels become 0 (so "same color" comparisons ignore hidden RGB).</summary>
    private static uint Clean(uint c) => (c >> 24) == 0 ? 0u : c;

    /// <summary>Export scale and frame rectangles (logical pixels) from out/&lt;stem&gt;.json, if any.</summary>
    private static (int Scale, List<PixRect> Frames) ReadMeta(string pngPath, int sheetW, int sheetH)
    {
        var scale = 1;
        var frames = new List<PixRect>();
        var json = Path.ChangeExtension(pngPath, ".json");
        if (File.Exists(json))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(json));
                var meta = root?["meta"];
                var s = meta?["assetscraft"]?["scale"]?.ToString() ?? meta?["scale"]?.ToString();
                if (int.TryParse(s, out var parsed) && parsed > 1 && sheetW % parsed == 0 && sheetH % parsed == 0) scale = parsed;
                var list = root?["frames"] switch
                {
                    JsonArray a => a.Select(n => n?["frame"]),
                    JsonObject o => o.Select(kv => kv.Value?["frame"]),
                    _ => [],
                };
                foreach (var f in list)
                {
                    if (f is null) continue;
                    int V(string k) => (int)(f[k]?.GetValue<double>() ?? 0);
                    frames.Add(new PixRect(V("x") / scale, V("y") / scale, Math.Max(1, V("w") / scale), Math.Max(1, V("h") / scale)));
                }
            }
            catch
            {
                // no metadata: whole image, scale 1
            }
        }
        return (scale, frames);
    }

    [RelayCommand]
    private void CreateBlank()
    {
        var w = Math.Clamp((int)(NewWidth ?? 32), 1, 1024);
        var h = Math.Clamp((int)(NewHeight ?? 32), 1, 1024);
        Width = w;
        Height = h;
        Scale = 1;
        Pixels = new uint[w * h];
        Frames = [new PixRect(0, 0, w, h)];
        _undo.Clear();
        _redo.Clear();
        Selection = null;
        HasImage = true;
        IsDirty = true;
        VersionLabel = "nova";
        OnPropertyChanged(nameof(ImageInfo));
        NotifyHistory();
        Changed?.Invoke();
        FitRequested?.Invoke();
    }

    [RelayCommand]
    private async Task Reload()
    {
        if (IsDirty && !await AskDiscard()) return;
        IsDirty = false;
        LoadFromConversation();
    }

    // ------------------------------------------------------------------ palette

    private void BuildPalette()
    {
        Palette.Clear();
        if (_owner.ActiveGame?.Palette is { Colors.Count: > 0 } gp)
        {
            PaletteName = $"Paleta do jogo · {gp.Name}";
            foreach (var c in gp.Colors)
                if (TryParseHex(c, out var argb)) Palette.Add(new PixelSwatch(argb));
        }
        else
        {
            PaletteName = "Paleta endesga32";
            foreach (var c in Endesga32) Palette.Add(new PixelSwatch(0xFF000000 | Convert.ToUInt32(c, 16)));
        }
    }

    private void RefreshImageColors()
    {
        ImageColors.Clear();
        foreach (var c in Pixels.Where(p => p != 0).GroupBy(p => p).OrderByDescending(g => g.Count()).Take(64))
            ImageColors.Add(new PixelSwatch(c.Key));
    }

    private void UseColor(uint c)
    {
        if (c == 0) return;
        var existing = RecentColors.FirstOrDefault(s => s.Argb == c);
        if (existing is not null) RecentColors.Remove(existing);
        RecentColors.Insert(0, new PixelSwatch(c));
        while (RecentColors.Count > 12) RecentColors.RemoveAt(RecentColors.Count - 1);
    }

    [RelayCommand]
    private void PickSwatch(PixelSwatch? s)
    {
        if (s is not null) Primary = s.Argb;
    }

    /// <summary>Right click on a swatch (set by the view).</summary>
    public void PickSecondary(PixelSwatch s) => Secondary = s.Argb;

    [RelayCommand]
    private void SwapColors() => (Primary, Secondary) = (Secondary, Primary);

    [RelayCommand]
    private void TransparentSecondary() => Secondary = 0;

    // ------------------------------------------------------------------ tools commands

    [RelayCommand]
    private void SetTool(string? name)
    {
        if (Enum.TryParse<PixelTool>(name, out var t))
        {
            if (t == PixelTool.Rect && Tool == PixelTool.Rect) RectFilled = !RectFilled;
            Tool = t;
        }
    }

    [RelayCommand]
    private void SetBrush(string? size)
    {
        if (int.TryParse(size, out var s)) BrushSize = Math.Clamp(s, 1, 4);
    }

    [RelayCommand] private void ZoomIn() => Zoom = Math.Min(96, Zoom < 1 ? Zoom * 2 : Math.Floor(Zoom) + Math.Max(1, Math.Floor(Zoom / 4)));
    [RelayCommand] private void ZoomOut() => Zoom = Math.Max(0.25, Zoom <= 1 ? Zoom / 2 : Math.Floor(Zoom) - Math.Max(1, Math.Floor(Zoom / 5)));
    [RelayCommand] private void ZoomFit() => FitRequested?.Invoke();

    // ------------------------------------------------------------------ history

    private Snapshot Take() => new(Width, Height, (uint[])Pixels.Clone(), Selection);

    private void Restore(Snapshot s)
    {
        Width = s.W;
        Height = s.H;
        Pixels = (uint[])s.Pixels.Clone();
        Selection = s.Selection;
    }

    private void PushUndo(Snapshot s)
    {
        _undo.Push(s);
        _redo.Clear();
        IsDirty = true;
        NotifyHistory();
    }

    private void NotifyHistory()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(Take());
        Restore(_undo.Pop());
        IsDirty = true;
        AfterEdit();
        NotifyHistory();
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(Take());
        Restore(_redo.Pop());
        IsDirty = true;
        AfterEdit();
        NotifyHistory();
    }

    private void AfterEdit()
    {
        OnPropertyChanged(nameof(ImageInfo));
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ pointer (called by the canvas)

    private bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
    private uint Get(int x, int y) => Pixels[y * Width + x];

    private void Set(int x, int y, uint c)
    {
        if (!InBounds(x, y)) return;
        if (Selection is { } s && !s.Contains(x, y) && !_moving) return; // painting is clipped to the selection
        Pixels[y * Width + x] = c;
    }

    private void Stamp(int x, int y, uint c)
    {
        var size = BrushSize;
        var o = (size - 1) / 2;
        for (var dy = 0; dy < size; dy++)
            for (var dx = 0; dx < size; dx++) Set(x - o + dx, y - o + dy, c);
    }

    private void StampLine(int x0, int y0, int x1, int y1, uint c, bool brush = true)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1, dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1, err = dx + dy;
        while (true)
        {
            if (brush) Stamp(x0, y0, c);
            else Set(x0, y0, c);
            if (x0 == x1 && y0 == y1) break;
            var e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    private uint StrokeColor => Tool == PixelTool.Eraser ? 0u : _strokeSecondary ? Secondary : Primary;

    public void PointerBegin(int x, int y, bool secondary)
    {
        if (!HasImage) return;
        _strokeSecondary = secondary;
        _strokeFrom = (x, y);
        _last = (x, y);
        switch (Tool)
        {
            case PixelTool.Picker:
                if (!InBounds(x, y)) return;
                var c = Get(x, y);
                if (secondary) Secondary = c;
                else Primary = c;
                _strokeStart = null;
                return;
            case PixelTool.Fill:
                if (!InBounds(x, y)) return;
                var before = Take();
                if (Flood(x, y, StrokeColor))
                {
                    PushUndo(before);
                    UseColor(StrokeColor);
                    AfterEdit();
                }
                _strokeStart = null;
                return;
            case PixelTool.Select:
                if (Selection is { } sel && sel.Contains(x, y) && !secondary)
                {
                    // lift the selected pixels; they follow the pointer until release
                    _strokeStart = Take();
                    _moving = true;
                    _moveOrigin = sel;
                    _moveBuffer = Copy(sel);
                }
                else
                {
                    _strokeStart = null;
                    Selection = InBounds(x, y) ? new PixRect(x, y, 1, 1) : null;
                }
                return;
        }
        _strokeStart = Take();
        if (Tool is PixelTool.Pencil or PixelTool.Eraser)
        {
            Stamp(x, y, StrokeColor);
            Changed?.Invoke();
        }
    }

    public void PointerMove(int x, int y)
    {
        Hover = (x, y);
        UpdateHover();
        if (_last is not { } last) return;
        if ((x, y) == last) return;
        _last = (x, y);
        switch (Tool)
        {
            case PixelTool.Pencil or PixelTool.Eraser when _strokeStart is not null:
                StampLine(last.X, last.Y, x, y, StrokeColor);
                Changed?.Invoke();
                break;
            case PixelTool.Rect or PixelTool.Line when _strokeStart is { } start:
                Restore(start);
                if (Tool == PixelTool.Line) StampLine(_strokeFrom.X, _strokeFrom.Y, x, y, StrokeColor);
                else DrawRect(PixRect.FromCorners(_strokeFrom.X, _strokeFrom.Y, x, y), StrokeColor);
                Changed?.Invoke();
                break;
            case PixelTool.Select when _moving && _strokeStart is { } start && _moveBuffer is { } buf:
                Restore(start);
                var o = _moveOrigin;
                var dx = x - _strokeFrom.X;
                var dy = y - _strokeFrom.Y;
                Fill(o, 0);
                var to = o with { X = o.X + dx, Y = o.Y + dy };
                Paste(buf, o.W, o.H, to.X, to.Y);
                Selection = to;
                Changed?.Invoke();
                break;
            case PixelTool.Select:
                var cx = Math.Clamp(x, 0, Width - 1);
                var cy = Math.Clamp(y, 0, Height - 1);
                Selection = PixRect.FromCorners(Math.Clamp(_strokeFrom.X, 0, Width - 1), Math.Clamp(_strokeFrom.Y, 0, Height - 1), cx, cy);
                break;
        }
    }

    public void PointerEnd()
    {
        if (_strokeStart is { } start)
        {
            if (!Pixels.AsSpan().SequenceEqual(start.Pixels))
            {
                PushUndo(start);
                if (Tool != PixelTool.Select) UseColor(StrokeColor);
                RefreshImageColors();
                AfterEdit();
            }
        }
        _strokeStart = null;
        _moving = false;
        _moveBuffer = null;
        _last = null;
    }

    public void PointerLeave()
    {
        Hover = null;
        HoverText = "";
        Changed?.Invoke();
    }

    private void UpdateHover()
    {
        if (Hover is not { } h || !InBounds(h.X, h.Y))
        {
            HoverText = Hover is { } o ? $"{o.X}, {o.Y}" : "";
            return;
        }
        var c = Get(h.X, h.Y);
        var frame = Frames.Select((f, i) => (f, i)).FirstOrDefault(t => t.f.Contains(h.X, h.Y));
        HoverText = $"{h.X}, {h.Y} · {(c == 0 ? "transparente" : ToHex(c))}" +
                    (Frames.Count > 1 && frame.f.W > 0 ? $" · quadro {frame.i} ({h.X - frame.f.X}, {h.Y - frame.f.Y})" : "");
    }

    private void DrawRect(PixRect r, uint c)
    {
        for (var y = r.Y; y <= r.Bottom; y++)
            for (var x = r.X; x <= r.Right; x++)
                if (RectFilled || x == r.X || x == r.Right || y == r.Y || y == r.Bottom) Set(x, y, c);
    }

    private bool Flood(int x, int y, uint c)
    {
        var target = Get(x, y);
        if (target == c) return false;
        var q = new Queue<(int, int)>();
        q.Enqueue((x, y));
        var changed = false;
        while (q.Count > 0)
        {
            var (px, py) = q.Dequeue();
            if (!InBounds(px, py) || Get(px, py) != target) continue;
            if (Selection is { } s && !s.Contains(px, py)) continue;
            Pixels[py * Width + px] = c;
            changed = true;
            q.Enqueue((px + 1, py));
            q.Enqueue((px - 1, py));
            q.Enqueue((px, py + 1));
            q.Enqueue((px, py - 1));
        }
        return changed;
    }

    private uint[] Copy(PixRect r)
    {
        var buf = new uint[r.W * r.H];
        for (var y = 0; y < r.H; y++)
            for (var x = 0; x < r.W; x++)
                buf[y * r.W + x] = InBounds(r.X + x, r.Y + y) ? Get(r.X + x, r.Y + y) : 0;
        return buf;
    }

    private void Paste(uint[] buf, int w, int h, int atX, int atY, bool transparentSkips = true)
    {
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var c = buf[y * w + x];
                if (transparentSkips && c == 0) continue;
                if (InBounds(atX + x, atY + y)) Pixels[(atY + y) * Width + atX + x] = c;
            }
    }

    private void Fill(PixRect r, uint c)
    {
        for (var y = r.Y; y <= r.Bottom; y++)
            for (var x = r.X; x <= r.Right; x++)
                if (InBounds(x, y)) Pixels[y * Width + x] = c;
    }

    // ------------------------------------------------------------------ transforms

    private PixRect Area => Selection ?? new PixRect(0, 0, Width, Height);

    private void Transform(Func<uint[], int, int, (uint[] Buf, int W, int H)?> op)
    {
        if (!HasImage) return;
        var area = Area;
        var before = Take();
        var result = op(Copy(area), area.W, area.H);
        if (result is not { } r) return;
        Fill(area, 0);
        Paste(r.Buf, r.W, r.H, area.X, area.Y, transparentSkips: false);
        if (Selection is not null) Selection = area with { W = r.W, H = r.H };
        PushUndo(before);
        AfterEdit();
    }

    [RelayCommand]
    private void FlipHorizontal() => Transform((b, w, h) =>
    {
        var o = new uint[b.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) o[y * w + (w - 1 - x)] = b[y * w + x];
        return (o, w, h);
    });

    [RelayCommand]
    private void FlipVertical() => Transform((b, w, h) =>
    {
        var o = new uint[b.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) o[(h - 1 - y) * w + x] = b[y * w + x];
        return (o, w, h);
    });

    [RelayCommand]
    private void Rotate90() => Transform((b, w, h) =>
    {
        if (w != h)
        {
            SetStatus("Girar 90° precisa de uma área quadrada: selecione um quadrado (M).", true);
            return null;
        }
        var o = new uint[b.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) o[x * w + (w - 1 - y)] = b[y * w + x];
        return (o, w, h);
    });

    /// <summary>Shifts the area 1px (wrapping around), e.g. "1,0" = right.</summary>
    [RelayCommand]
    private void Shift(string? delta)
    {
        var parts = (delta ?? "0,0").Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var dx) || !int.TryParse(parts[1], out var dy)) return;
        Transform((b, w, h) =>
        {
            var o = new uint[b.Length];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++) o[((y + dy) % h + h) % h * w + ((x + dx) % w + w) % w] = b[y * w + x];
            return (o, w, h);
        });
    }

    [RelayCommand]
    private void SelectAll()
    {
        if (HasImage) Selection = new PixRect(0, 0, Width, Height);
    }

    [RelayCommand]
    private void Deselect() => Selection = null;

    [RelayCommand]
    private void DeleteSelection()
    {
        if (Selection is not { } s) return;
        var before = Take();
        Fill(s, 0);
        PushUndo(before);
        AfterEdit();
    }

    [RelayCommand]
    private void CopySelection()
    {
        if (!HasImage) return;
        var a = Area;
        _clipboard = Copy(a);
        _clipW = a.W;
        _clipH = a.H;
        SetStatus($"Copiado {a.W}×{a.H}", false);
    }

    [RelayCommand]
    private void PasteClipboard()
    {
        if (_clipboard is null || !HasImage) return;
        var at = Selection is { } s ? (s.X, s.Y) : (0, 0);
        var before = Take();
        Selection = null;
        Paste(_clipboard, _clipW, _clipH, at.Item1, at.Item2);
        Selection = new PixRect(at.Item1, at.Item2, Math.Min(_clipW, Width - at.Item1), Math.Min(_clipH, Height - at.Item2));
        Tool = PixelTool.Select;
        PushUndo(before);
        AfterEdit();
    }

    // ------------------------------------------------------------------ save

    [RelayCommand]
    private async Task Save()
    {
        if (!HasImage || IsSaving) return;
        if (_conv.IsBusy)
        {
            SetStatus("Espere o Claude terminar antes de salvar uma versão.", true);
            return;
        }
        IsSaving = true;
        try
        {
            var outDir = _conv.Project.OutputDir;
            Directory.CreateDirectory(outDir);
            var stem = _sourcePath is not null ? ProjectViewModel.TitleOf(Path.GetFileName(_sourcePath)) : Slug(_conv.Project.Name);
            var next = Directory.EnumerateFiles(outDir, "*.png")
                .Select(f => VersionRe.Match(Path.GetFileNameWithoutExtension(f)))
                .Where(m => m.Success && string.Equals(m.Groups["base"].Value, stem, StringComparison.OrdinalIgnoreCase))
                .Select(m => int.Parse(m.Groups["n"].Value))
                .DefaultIfEmpty(0).Max() + 1;
            var name = $"{stem}-v{next}";
            var png = Path.Combine(outDir, name + ".png");
            var json = Path.Combine(outDir, name + ".json");
            var (w, h, px, scale, frames, source) = (Width, Height, (uint[])Pixels.Clone(), Scale, Frames.ToList(), _sourcePath);

            await Task.Run(() =>
            {
                WritePng(png, w, h, px, scale);
                var oldJson = source is null ? null : Path.ChangeExtension(source, ".json");
                if (oldJson is not null && File.Exists(oldJson))
                {
                    var oldStem = Path.GetFileNameWithoutExtension(source)!;
                    File.WriteAllText(json, File.ReadAllText(oldJson).Replace(oldStem, name));
                }
                else File.WriteAllText(json, MinimalMeta(name, w, h, scale, stem));
            });

            var cell = frames.Count > 0 ? $"{frames[0].W}x{frames[0].H}" : $"{w}x{h}";
            var rel = $"out/{name}.png";
            _conv.Session.AddAppChange(
                $"Pixels editados à mão no editor → {name}.png",
                $"O usuário editou pixels à mão no editor do app e salvou como {rel} (nova versão). Antes da sua próxima " +
                $"mudança, sincronize a fonte com essa imagem: `node tools/sprite.mjs inspect {rel} --cell {cell} --to sprites/{stem}.sprite.json` " +
                $"(depois refaça as animações/quadros e o export.scale {scale} como estavam) e trabalhe a partir dela; não desfaça a edição.");

            _sourcePath = png;
            IsDirty = false;
            _conv.RefreshFilesCommand.Execute(null);
            if (_conv.Sprites.FirstOrDefault(s => s.FullPath == png) is { } saved) _conv.SelectedSprite = saved;
            VersionLabel = $"v{next}";
            Frames = frames.Count > 0 ? frames : [new PixRect(0, 0, w, h)];
            SetStatus($"Salvo como {name}.png", false);
        }
        catch (Exception ex)
        {
            SetStatus($"Falha ao salvar: {ex.Message}", true);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private static void WritePng(string path, int w, int h, uint[] px, int scale)
    {
        var sw = w * scale;
        var sh = h * scale;
        var info = new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bmp = new SKBitmap(info);
        var sheet = new int[sw * sh];
        for (var y = 0; y < sh; y++)
            for (var x = 0; x < sw; x++)
                sheet[y * sw + x] = unchecked((int)px[y / scale * w + x / scale]);
        System.Runtime.InteropServices.Marshal.Copy(sheet, 0, bmp.GetPixels(), sheet.Length);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) data.SaveTo(fs);
        File.Move(tmp, path, overwrite: true);
    }

    private static string MinimalMeta(string name, int w, int h, int scale, string stem)
    {
        var fw = w * scale;
        var fh = h * scale;
        var meta = new JsonObject
        {
            ["frames"] = new JsonArray(new JsonObject
            {
                ["filename"] = "idle 0",
                ["frame"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["w"] = fw, ["h"] = fh },
                ["rotated"] = false,
                ["trimmed"] = false,
                ["spriteSourceSize"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["w"] = fw, ["h"] = fh },
                ["sourceSize"] = new JsonObject { ["w"] = fw, ["h"] = fh },
                ["duration"] = 100,
            }),
            ["meta"] = new JsonObject
            {
                ["app"] = "AssetsCraft",
                ["version"] = "1",
                ["image"] = name + ".png",
                ["format"] = "RGBA8888",
                ["size"] = new JsonObject { ["w"] = fw, ["h"] = fh },
                ["scale"] = scale.ToString(),
                ["frameTags"] = new JsonArray(new JsonObject { ["name"] = "idle", ["from"] = 0, ["to"] = 0, ["direction"] = "forward" }),
                ["assetscraft"] = new JsonObject
                {
                    ["source"] = $"sprites/{stem}.sprite.json",
                    ["frameSize"] = new JsonObject { ["w"] = w, ["h"] = h },
                    ["scale"] = scale,
                    ["padding"] = 0,
                    ["animations"] = new JsonObject { ["idle"] = new JsonObject { ["fps"] = 6, ["loop"] = true, ["pingPong"] = false, ["frames"] = 1 } },
                    ["editedByHand"] = true,
                },
            },
        };
        return meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string Slug(string name)
    {
        var s = Regex.Replace(name.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD), @"\p{Mn}", "");
        s = Regex.Replace(s, "[^a-z0-9]+", "-").Trim('-');
        if (s.Length > 40) s = s[..40].Trim('-');
        return s.Length == 0 ? "sprite" : s;
    }

    // ------------------------------------------------------------------ close

    private Task<bool> AskDiscard() => _owner.Confirm?.Invoke("Descartar alterações?",
        $"O editor de “{_conv.Project.Name}” tem pixels não salvos. Salve como nova versão (Ctrl+S) ou descarte.",
        "Descartar") ?? Task.FromResult(true);

    public override async Task<bool> CanCloseAsync() => !IsDirty || await AskDiscard();

    public override void OnClosed() => _conv.PropertyChanged -= OnConvPropertyChanged;

    // ------------------------------------------------------------------ helpers

    private void SetStatus(string text, bool error)
    {
        Status = text;
        StatusIsError = error;
    }

    public static string ToHex(uint argb) => (argb >> 24) == 0 ? "transparente"
        : (argb >> 24) == 0xFF ? $"#{argb & 0xFFFFFF:x6}" : $"#{argb & 0xFFFFFF:x6}{argb >> 24:x2}";

    public static bool TryParseHex(string? text, out uint argb)
    {
        argb = 0;
        var t = (text ?? "").Trim().TrimStart('#');
        if (t.Length == 6 && uint.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            argb = 0xFF000000 | rgb;
            return true;
        }
        if (t.Length == 8 && uint.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out var rgba))
        {
            argb = (rgba & 0xFF) << 24 | rgba >> 8;
            return true;
        }
        return false;
    }
}
