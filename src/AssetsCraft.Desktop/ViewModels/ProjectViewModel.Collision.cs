using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// A "color" of the collision palette: what the tools paint in the Colisão view (0 free, 1 wall, 2-5 the diagonal
/// half blocks ◣ ◢ ◤ ◥, the solid half).
/// </summary>
public sealed partial class CollisionInkItem(int shape, string label, string tip, string geometry) : ObservableObject
{
    public int Shape { get; } = shape;
    public string Label { get; } = label;
    public string Tip { get; } = tip;
    public Avalonia.Media.Geometry Geometry { get; } = Avalonia.Media.Geometry.Parse(geometry);
    public bool IsFree => Shape == 0;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>What the map canvas needs to draw and edit the collision (world pixels for the boxes).</summary>
public interface ICollisionEditor
{
    bool IsCollisionMode { get; }
    bool ShowCollision { get; }
    CollisionMap? Collision { get; }
    CollisionBox? SelectedBox { get; }
    /// <summary>Box being dragged (Caixa), for the preview.</summary>
    CollisionBox? DraftBox { get; }
    void CollisionUndo();
    void DeleteSelectedBox();
    void CollisionEscape();
    event Action? CollisionChanged;
}

/// <summary>
/// Collision editor of the map: shows the game's walls over the map (ground rule + cells forced solid/free + free
/// boxes in pixels) and edits them. Saving writes &lt;map&gt;.collision.json in the game's Content, which the game
/// reads when it loads the map. Independent from the map versions: no render, no new version.
/// </summary>
public sealed partial class ProjectViewModel : ICollisionEditor
{
    private CollisionMap? _savedCollision;
    private readonly Stack<CollisionMap> _collisionUndo = new();
    private readonly Stack<CollisionMap> _collisionRedo = new();
    private (int X, int Y)? _boxFrom;

    public event Action? CollisionChanged;

    /// <summary>Paint tab mode: false = pintura (tiles), true = colisão.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaintMode))]
    private bool _isCollisionMode;

    public bool IsPaintMode => !IsCollisionMode;

    /// <summary>Collision drawn over the map (in the asset tab too).</summary>
    [ObservableProperty] private bool _showCollision;

    [ObservableProperty] private CollisionMap? _collision;

    /// <summary>The collision palette: Parede, Livre and the four diagonal half tiles.</summary>
    public IReadOnlyList<CollisionInkItem> CollisionInks { get; } =
    [
        new(1, "Parede", "Parede: ninguém passa (1)", "M0,0 H14 V14 H0 Z"),
        new(0, "Livre", "Livre: dá para andar (2)", "M0,0 H14 V14 H0 Z"),
        new(2, "Meio · baixo esq.", "Meio tile na diagonal, cheio embaixo à esquerda (3)", "M0,0 V14 H14 Z"),
        new(3, "Meio · baixo dir.", "Meio tile na diagonal, cheio embaixo à direita (4)", "M14,0 V14 H0 Z"),
        new(4, "Meio · cima esq.", "Meio tile na diagonal, cheio em cima à esquerda (5)", "M0,0 H14 L0,14 Z"),
        new(5, "Meio · cima dir.", "Meio tile na diagonal, cheio em cima à direita (6)", "M0,0 H14 V14 Z"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MapToolHint))]
    private CollisionInkItem? _selectedCollisionInk;

    partial void OnSelectedCollisionInkChanged(CollisionInkItem? value)
    {
        foreach (var i in CollisionInks) i.IsSelected = i == value;
        RefreshBrush();
    }

    [RelayCommand]
    private void PickCollisionInk(CollisionInkItem? ink)
    {
        if (ink is null) return;
        SelectedCollisionInk = ink;
        if (MapViewMode != MapViewMode.Collision) MapViewMode = MapViewMode.Collision;
        // as picking a tile in Tiled: a tool that paints takes it
        if (MapTool is not (MapTool.Stamp or MapTool.RoundBrush or MapTool.Terrain or MapTool.Bucket or MapTool.Shape)) MapTool = MapTool.Stamp;
    }

    public bool IsBoxTool => MapTool == MapTool.CollisionBox;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedBox), nameof(SelectedBoxText))]
    private CollisionBox? _selectedBox;

    public CollisionBox? DraftBox { get; private set; }

    public bool HasSelectedBox => SelectedBox is not null;
    public string SelectedBoxText => SelectedBox is { } b ? $"Caixa x {b.X} · y {b.Y} · {b.W}×{b.H} px" : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCollisionChanges))]
    [NotifyCanExecuteChangedFor(nameof(SaveCollisionCommand), nameof(DiscardCollisionCommand))]
    private bool _isCollisionDirty;

    public bool HasCollisionChanges => IsCollisionDirty;

    [ObservableProperty] private string _collisionStatus = "";
    [ObservableProperty] private bool _collisionFailed;
    [ObservableProperty] private string _collisionStats = "";

    /// <summary>What in the game's collision file no longer matches the map (empty = in line).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCollisionIssues))]
    private string _collisionIssues = "";

    public bool HasCollisionIssues => CollisionIssues.Length > 0;

    /// <summary>The game has a hand-edited collision file for this map (it overrides the map's ground rule).</summary>
    [ObservableProperty] private bool _hasCollisionFile;

    public string CollisionPath => Game is { } g && Map is { } m ? CollisionMap.PathFor(g.ContentRoot, m, Project.Name) : "";
    public string CollisionPathText => CollisionPath is { Length: > 0 } p && Game is { } g
        ? System.IO.Path.GetRelativePath(g.Path, p).Replace('\\', '/') : "vincule o projeto do jogo";

    /// <summary>
    /// The one collision file of the map, in the conversation (maps/&lt;map&gt;.collision.json): the brush and the
    /// assistant both edit it, and every save mirrors it to the game (<see cref="CollisionPath"/>).
    /// </summary>
    public string CollisionWorkPath => Map is null ? ""
        : Path.Combine(Project.Path, "maps", CollisionPath is { Length: > 0 } gp ? Path.GetFileName(gp)
            : CollisionMap.PathFor("", Map, Project.Name) is var fp ? Path.GetFileName(fp) : "mapa.collision.json");

    private DateTime _collisionWorkStamp;
    private CancellationTokenSource? _collisionSaveDelay;

    partial void OnIsCollisionModeChanged(bool value)
    {
        SelectedCollisionInk ??= CollisionInks[0];
        if (value)
        {
            EnsureCollision();
            ShowCollision = true;
        }
        SelectedBox = null;
        OnPropertyChanged(nameof(MapHoverText));
        CollisionChanged?.Invoke();
        PaintChanged?.Invoke();
    }

    partial void OnShowCollisionChanged(bool value)
    {
        if (value && MapViewMode != MapViewMode.Collision) MapViewMode = MapViewMode.Collision;
        else if (!value && MapViewMode == MapViewMode.Collision) MapViewMode = MapViewMode.Normal;
        if (value) EnsureCollision();
        CollisionChanged?.Invoke();
    }

    partial void OnSelectedBoxChanged(CollisionBox? value) => CollisionChanged?.Invoke();

    /// <summary>Loads the game's collision file of this map (once per map; kept while there are unsaved edits).</summary>
    private void EnsureCollision()
    {
        if (Collision is not null || Map is null) return;
        ReloadCollision();
    }

    private void ReloadCollision()
    {
        try
        {
            var path = CollisionPath;
            var work = CollisionWorkPath;
            // the newest of the two wins (the game's copy may have been edited outside, or be the only one)
            if (work.Length > 0 && path.Length > 0 && File.Exists(path)
                && (!File.Exists(work) || File.GetLastWriteTimeUtc(path) > File.GetLastWriteTimeUtc(work).AddSeconds(1)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(work)!);
                File.Copy(path, work, overwrite: true);
            }
            var from = work.Length > 0 && File.Exists(work) ? work : path;
            var loaded = from.Length > 0 ? CollisionMap.Load(from) : new CollisionMap();
            _collisionWorkStamp = work.Length > 0 && File.Exists(work) ? File.GetLastWriteTimeUtc(work) : default;
            if (Map is { } m && m.Layers.All(l => l.Name != loaded.Layer) && m.Layers.Count > 0)
                loaded.Layer = m.Layers.FirstOrDefault(l => l.Name is "chao" or "ground" or "terreno")?.Name ?? m.Layers[0].Name;
            LoadCollisionShapes(loaded, path);
            Collision = loaded;
            _savedCollision = loaded.Clone();
            _collisionUndo.Clear();
            _collisionRedo.Clear();
            IsCollisionDirty = false;
            CollisionFailed = false;
            CollisionStatus = File.Exists(path) ? $"No jogo: {CollisionPathText}" : $"Ainda sem colisão editada: a primeira edição cria {CollisionPathText}";
            // what went stale against the map (cells the map now walls or frees, a new size…) is fixed quietly
            if (Map is { } map && File.Exists(from) && loaded.Clone().Tidy(map).Count > 0)
            {
                loaded.Tidy(map);
                ScheduleCollisionSave();
            }
        }
        catch (Exception ex)
        {
            Collision = new CollisionMap();
            _savedCollision = Collision.Clone();
            CollisionFailed = true;
            CollisionStatus = "Não foi possível ler a colisão: " + ex.Message;
        }
        UpdateCollisionStats();
        OnPropertyChanged(nameof(CollisionPathText));
        CollisionChanged?.Invoke();
    }

    /// <summary>The map's generated collision layer (ravine walls…), the same CSV the game reads.</summary>
    private void LoadCollisionShapes(CollisionMap cmap, string collisionPath)
    {
        if (Game is not { } g || Map is not { } m || collisionPath.Length == 0) return;
        var shapesPath = CollisionMap.ShapesPathFor(g.ContentRoot, m, collisionPath);
        cmap.ShapesPath = File.Exists(shapesPath) ? shapesPath : null;
        cmap.Shapes = CollisionMap.LoadShapes(shapesPath, m.Width, m.Height);
    }

    /// <summary>A new map version keeps the edits (they are per cell/pixel, not per version).</summary>
    private void OnMapReloadedForCollision()
    {
        OnPropertyChanged(nameof(CollisionPathText));
        if (Collision is null) return;
        if (!IsCollisionDirty) ReloadCollision();
        else
        {
            LoadCollisionShapes(Collision, CollisionPath);
            UpdateCollisionStats();
        }
    }

    private void UpdateCollisionStats()
    {
        HasCollisionFile = CollisionPath is { Length: > 0 } cp && File.Exists(cp);
        if (Collision is not { } c || Map is not { } m) { CollisionStats = ""; CollisionIssues = ""; return; }
        CollisionIssues = "";
        int full = 0, slopes = 0;
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
            {
                var shape = c.ShapeOf(m, x, y);
                if (shape == 1) full++;
                else if (shape > 1) slopes++;
            }
        CollisionStats = $"{full} tiles de parede · {slopes} meio-bloco · {c.Boxes.Count} caixas";
    }

    private void Touch()
    {
        IsCollisionDirty = _savedCollision is null || Collision is null || !Collision.SameAs(_savedCollision);
        UpdateCollisionStats();
        CollisionChanged?.Invoke();
    }

    /// <summary>Saves a moment later: only for what the app fixes by itself (Ctrl+S saves the user's edits, as in Tiled).</summary>
    private void ScheduleCollisionSave()
    {
        _collisionSaveDelay?.Cancel();
        var cts = _collisionSaveDelay = new CancellationTokenSource();
        _ = SaveLaterAsync(cts.Token);

        async Task SaveLaterAsync(CancellationToken token)
        {
            try { await Task.Delay(450, token); }
            catch (OperationCanceledException) { return; }
            if (_collisionStroke || _boxFrom is not null) { ScheduleCollisionSave(); return; }
            await SaveCollision();
        }
    }

    /// <summary>Writes the collision to the conversation's file and mirrors it to the game.</summary>
    private void WriteCollision(CollisionMap snapshot, MapDocument m)
    {
        var work = CollisionWorkPath;
        if (work.Length > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(work)!);
            snapshot.Save(work, m);
        }
        if (CollisionPath is { Length: > 0 } game)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(game)!);
            if (work.Length > 0) File.Copy(work, game, overwrite: true);
            else snapshot.Save(game, m);
        }
        if (work.Length > 0) _collisionWorkStamp = File.GetLastWriteTimeUtc(work);
        QueueGameFolderSave();
    }

    /// <summary>
    /// After a turn of the assistant: if it changed maps/&lt;map&gt;.collision.json, the map shows it and the game gets it.
    /// </summary>
    private async Task SyncCollisionFromWorkspaceAsync()
    {
        if (Map is not { } m || CollisionWorkPath is not { Length: > 0 } work || !File.Exists(work)) return;
        if (File.GetLastWriteTimeUtc(work) == _collisionWorkStamp) return;
        try
        {
            var edited = CollisionMap.Load(work);
            if (CollisionPath is { Length: > 0 } game)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(game)!);
                await Task.Run(() => File.Copy(work, game, overwrite: true));
            }
            _collisionWorkStamp = File.GetLastWriteTimeUtc(work);
            if (Collision is not null) ReloadCollision();
            CollisionStatus = $"Colisão atualizada pelo assistente e salva no jogo · {DateTime.Now:HH:mm}";
        }
        catch (Exception ex)
        {
            CollisionFailed = true;
            CollisionStatus = "A colisão editada pelo assistente não pôde ser lida: " + ex.Message;
        }
    }

    private void PushCollisionUndo()
    {
        if (Collision is null) return;
        // a new edit drops what Ctrl+Y could put back (kept aside in case the edit changes nothing)
        _redoBeforePush = _collisionRedo.Count > 0 ? _collisionRedo.ToArray() : null;
        _collisionRedo.Clear();
        _collisionUndo.Push(Collision.Clone());
        if (_collisionUndo.Count > 200)
        {
            var keep = _collisionUndo.Take(150).Reverse().ToList();
            _collisionUndo.Clear();
            foreach (var k in keep) _collisionUndo.Push(k);
        }
    }

    // ------------------------------------------------------------------ the collision box tool (C)

    /// <summary>
    /// Caixa: a press on a box selects it (right button deletes it), elsewhere starts a new box in pixels.
    /// True: a box is being dragged (move and release follow).
    /// </summary>
    public bool BoxPress(double px, double py, bool right)
    {
        EnsureCollision();
        if (Collision is not { } c) return false;
        var hit = c.Boxes.LastOrDefault(b => b.Contains(px, py));
        var hitAny = c.Boxes.Any(b => b.Contains(px, py));
        if (right)
        {
            if (hitAny)
            {
                PushCollisionUndo();
                c.Boxes.Remove(hit);
                if (SelectedBox == hit) SelectedBox = null;
                Touch();
            }
            return false;
        }
        if (hitAny)
        {
            SelectedBox = hit;
            return false;
        }
        SelectedBox = null;
        _boxFrom = (Snap(px), Snap(py));
        DraftBox = new CollisionBox(_boxFrom.Value.X, _boxFrom.Value.Y, 0, 0);
        CollisionChanged?.Invoke();
        return true;
    }

    public void BoxMove(double px, double py)
    {
        if (_boxFrom is not { } from) return;
        DraftBox = CollisionBox.Between(from.X, from.Y, Snap(px), Snap(py));
        CollisionChanged?.Invoke();
    }

    public void BoxRelease()
    {
        if (_boxFrom is not null && DraftBox is { W: >= 2, H: >= 2 } box && Collision is { } c)
        {
            PushCollisionUndo();
            c.Boxes.Add(box);
            SelectedBox = box;
            Touch();
        }
        _boxFrom = null;
        DraftBox = null;
        CollisionChanged?.Invoke();
    }

    /// <summary>The box being drawn is dropped (Esc, another tool).</summary>
    private void BoxCancel()
    {
        if (_boxFrom is null && DraftBox is null) return;
        _boxFrom = null;
        DraftBox = null;
        CollisionChanged?.Invoke();
    }

    /// <summary>Boxes snap to 2 px (pixel art at 16 px tiles: fine enough, easy to hit).</summary>
    private static int Snap(double v) => (int)Math.Round(v / 2) * 2;

    private CollisionMap[]? _redoBeforePush;

    /// <summary>The edit changed nothing: its undo snapshot goes, and the redo steps come back.</summary>
    private void DropCollisionUndo()
    {
        if (_collisionUndo.Count > 0) _collisionUndo.Pop();
        if (_redoBeforePush is { } kept)
        {
            _collisionRedo.Clear();
            for (var i = kept.Length - 1; i >= 0; i--) _collisionRedo.Push(kept[i]);
        }
        _redoBeforePush = null;
    }

    public void CollisionUndo()
    {
        if (_collisionStroke || _collisionUndo.Count == 0 || Collision is null) return;
        _collisionRedo.Push(Collision.Clone());
        Collision = _collisionUndo.Pop();
        SelectedBox = null;
        Touch();
    }

    public void CollisionRedo()
    {
        if (_collisionStroke || _collisionRedo.Count == 0 || Collision is null) return;
        _collisionUndo.Push(Collision.Clone());
        Collision = _collisionRedo.Pop();
        SelectedBox = null;
        Touch();
    }

    /// <summary>Esc on the collision: drops the box being drawn and the selected box.</summary>
    public void CollisionEscape()
    {
        DraftBox = null;
        SelectedBox = null;
        _boxFrom = null;
        CollisionChanged?.Invoke();
    }

    /// <summary>Walls (or frees) every cell of the selected area(s).</summary>
    [RelayCommand]
    private void SetSelectionSolid(string? solid)
    {
        if (MapSelection is not { Count: > 0 } sel || Map is not { } m) return;
        EnsureCollision();
        if (Collision is not { } c) return;
        PushCollisionUndo();
        var block = solid != "0";
        var changed = false;
        foreach (var a in sel)
            for (var y = a.Y; y <= a.Bottom; y++)
                for (var x = a.X; x <= a.Right; x++)
                    changed |= c.SetSolid(m, x, y, block);
        if (changed) Touch();
        else DropCollisionUndo();
    }

    /// <summary>Quotes the selection as a collision request: the assistant edits the same collision file.</summary>
    [RelayCommand]
    private void AskCollisionForSelection()
    {
        if (MapSelection is not { Count: > 0 } sel) return;
        AppendToInput("[colisão: " + string.Join("; ", sel.Select(s => s.IsCell ? $"tile {s.X},{s.Y}"
            : $"área x {s.X}–{s.Right}, y {s.Y}–{s.Bottom}")) + "] ");
    }

    [RelayCommand]
    public void DeleteSelectedBox()
    {
        if (SelectedBox is not { } b || Collision is not { } c) return;
        PushCollisionUndo();
        c.Boxes.Remove(b);
        SelectedBox = null;
        Touch();
    }

    /// <summary>Nudges/resizes the selected box: "x:-1", "w:2"… (the arrows of the panel).</summary>
    [RelayCommand]
    private void NudgeBox(string? arg)
    {
        if (SelectedBox is not { } b || Collision is not { } c || arg?.Split(':') is not [var field, var amount]
            || !int.TryParse(amount, out var d)) return;
        var nb = field switch
        {
            "x" => b with { X = b.X + d },
            "y" => b with { Y = b.Y + d },
            "w" => b with { W = Math.Max(2, b.W + d) },
            "h" => b with { H = Math.Max(2, b.H + d) },
            _ => b,
        };
        var i = c.Boxes.IndexOf(b);
        if (i < 0 || nb == b) return;
        PushCollisionUndo();
        c.Boxes[i] = nb;
        SelectedBox = nb;
        Touch();
    }

    [RelayCommand]
    private void UndoCollision() => CollisionUndo();

    [RelayCommand(CanExecute = nameof(IsCollisionDirty))]
    private void DiscardCollision() => ReloadCollision();

    /// <summary>Drops what the map already does or no longer has, and saves.</summary>
    [RelayCommand]
    private async Task FixCollision()
    {
        if (Collision is not { } c || Map is not { } m) return;
        PushCollisionUndo();
        var changes = c.Tidy(m);
        Touch();
        if (changes.Count == 0) return;
        await SaveCollision();
        if (!CollisionFailed) CollisionStatus = $"Corrigido e salvo · {string.Join("; ", changes)}";
    }

    /// <summary>
    /// Deletes the hand-edited collision file (and the copies in the game's build output), so only the map decides:
    /// ground walls ^ ~ _ plus the generated collision layer.
    /// </summary>
    [RelayCommand]
    private async Task DeleteCollisionFile()
    {
        if (Game is not { } g || CollisionPath is not { Length: > 0 } path || _flow is null) return;
        if (!await _flow.ConfirmAsync("Apagar as edições de colisão à mão?",
                $"Apaga {CollisionPathText} do jogo (e as cópias da pasta de build). A colisão passa a vir só do mapa: "
                + "^ montanha, ~ água e _ ravina na camada do chão, mais a camada de colisão gerada (barrancos). "
                + $"Somem {Collision?.Add.Count ?? 0} bloqueios, {Collision?.Remove.Count ?? 0} liberações e {Collision?.Boxes.Count ?? 0} caixas feitos à mão.",
                "Apagar")) return;
        try
        {
            var n = await Task.Run(() => CollisionMap.DeleteWithBuildCopies(path, g.ContentRoot));
            if (CollisionWorkPath is { Length: > 0 } work && File.Exists(work)) File.Delete(work);
            ReloadCollision();
            CollisionStatus = $"Apagado ({n} {(n == 1 ? "arquivo" : "arquivos")}): a colisão agora vem só do mapa";
            _session.AddAppChange($"Colisão à mão apagada · {CollisionPathText}",
                $"O usuário apagou {CollisionPathText} (e as cópias do build). A colisão do mapa agora vem só da regra do chão e da camada .colisao.csv.");
        }
        catch (Exception ex)
        {
            CollisionFailed = true;
            CollisionStatus = "Não foi possível apagar: " + ex.Message;
        }
    }

    /// <summary>
    /// After the map goes to the game: re-reads the collision file against the new map and fixes what went stale
    /// (cells the map now walls or frees by itself, a missing wall char, a new size), so the hand edits never hide
    /// the new map. Unsaved edits are left alone (the panel shows what is stale).
    /// </summary>
    private async Task SyncCollisionWithMapAsync()
    {
        if (Game is null || Map is not { } m || CollisionPath is not { Length: > 0 } path || !File.Exists(path)) return;
        if (IsCollisionDirty)
        {
            UpdateCollisionStats();
            return;
        }
        ReloadCollision();
        if (Collision is not { } c || CollisionFailed) return;
        var changes = c.Tidy(m);
        if (changes.Count == 0) return;
        try
        {
            var snapshot = c.Clone();
            await Task.Run(() => WriteCollision(snapshot, m));
            _savedCollision = snapshot;
            Touch();
            CollisionStatus = $"Ajustada ao mapa enviado · {string.Join("; ", changes)}";
            ExportInfo = (ExportInfo is { Length: > 0 } info ? info + "\n" : "") + $"Colisão à mão ajustada ao mapa novo: {string.Join("; ", changes)}.";
            _session.AddAppChange($"Colisão ajustada ao mapa · {CollisionPathText}",
                $"Ao enviar o mapa, o app ajustou {CollisionPathText} ao mapa novo: {string.Join("; ", changes)}.");
        }
        catch (Exception ex)
        {
            CollisionFailed = true;
            CollisionStatus = "Não foi possível ajustar a colisão: " + ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(IsCollisionDirty))]
    private async Task SaveCollision()
    {
        if (Collision is not { } c || Map is not { } m) return;
        var path = CollisionPath;
        if (path.Length == 0)
        {
            CollisionFailed = true;
            CollisionStatus = "Vincule o projeto do jogo para salvar a colisão.";
            return;
        }
        try
        {
            var snapshot = c.Clone();
            await Task.Run(() => WriteCollision(snapshot, m));
            _savedCollision = snapshot;
            IsCollisionDirty = Collision is null || !Collision.SameAs(snapshot);
            CollisionFailed = false;
            CollisionStatus = $"Salvo no jogo · {DateTime.Now:HH:mm} · {CollisionStats}";
            NoteCollisionEditForAssistant();
        }
        catch (Exception ex)
        {
            CollisionFailed = true;
            CollisionStatus = "Falhou ao salvar: " + ex.Message;
        }
    }

    private DateTime _collisionNotedAt;

    /// <summary>Tells the assistant (once every few minutes, not per stroke) that the collision file changed.</summary>
    private void NoteCollisionEditForAssistant()
    {
        if (DateTime.UtcNow - _collisionNotedAt < TimeSpan.FromMinutes(3)) return;
        _collisionNotedAt = DateTime.UtcNow;
        var rel = CollisionWorkPath is { Length: > 0 } w ? Path.GetRelativePath(Project.Path, w).Replace('\\', '/') : "";
        _session.AddAppChange($"Colisão editada · {rel}",
            $"O usuário editou a colisão do mapa pelo pincel; está em {rel} (o app espelha em {CollisionPathText} no jogo). "
            + "Leia o arquivo antes de mexer na colisão: as edições dele e as suas são o mesmo arquivo.");
    }
}
