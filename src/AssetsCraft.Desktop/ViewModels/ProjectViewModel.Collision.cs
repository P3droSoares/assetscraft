using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

public enum CollisionTool { Block, Free, Reset, Box }

/// <summary>What the map canvas needs to draw and edit the collision (world pixels for the boxes).</summary>
public interface ICollisionEditor
{
    bool IsCollisionMode { get; }
    bool ShowCollision { get; }
    CollisionMap? Collision { get; }
    CollisionBox? SelectedBox { get; }
    /// <summary>Box being dragged (Caixa), for the preview.</summary>
    CollisionBox? DraftBox { get; }
    int BrushSize { get; }
    /// <summary>Left button (erase = right button: frees the cell / deletes the box).</summary>
    void CollisionBegin(double px, double py, bool erase);
    void CollisionMove(double px, double py);
    void CollisionEnd();
    void CollisionUndo();
    void CollisionKey(CollisionTool tool);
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
    private (int X, int Y)? _boxFrom;
    private bool _collisionDrag;
    private bool _collisionErase;

    public event Action? CollisionChanged;

    /// <summary>Paint tab mode: false = pintura (tiles), true = colisão.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaintMode))]
    private bool _isCollisionMode;

    public bool IsPaintMode => !IsCollisionMode;

    /// <summary>Collision drawn over the map (in the asset tab too).</summary>
    [ObservableProperty] private bool _showCollision;

    [ObservableProperty] private CollisionMap? _collision;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlockTool), nameof(IsFreeTool), nameof(IsResetTool), nameof(IsBoxTool), nameof(CollisionHint))]
    private CollisionTool _collisionTool = CollisionTool.Block;

    public bool IsBlockTool => CollisionTool == CollisionTool.Block;
    public bool IsFreeTool => CollisionTool == CollisionTool.Free;
    public bool IsResetTool => CollisionTool == CollisionTool.Reset;
    public bool IsBoxTool => CollisionTool == CollisionTool.Box;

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

    public string CollisionPath => Game is { } g && Map is { } m ? CollisionMap.PathFor(g.ContentRoot, m, Project.Name) : "";
    public string CollisionPathText => CollisionPath is { Length: > 0 } p && Game is { } g
        ? System.IO.Path.GetRelativePath(g.Path, p).Replace('\\', '/') : "vincule o projeto do jogo";

    public string CollisionHint => CollisionTool switch
    {
        CollisionTool.Block => "Bloquear: pinte as células onde ninguém passa. Botão direito libera.",
        CollisionTool.Free => "Liberar: pinte as células onde se pode andar (ex.: passagem na água). Botão direito bloqueia.",
        CollisionTool.Reset => "Restaurar: volta a célula à regra do chão (montanha, água e ravina são parede).",
        _ => "Caixa: arraste para criar uma caixa em pixels (casas, cercas, pedras do PNG). Clique numa caixa para selecionar; Delete ou botão direito apaga.",
    };

    partial void OnIsCollisionModeChanged(bool value)
    {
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
            var loaded = path.Length > 0 ? CollisionMap.Load(path) : new CollisionMap();
            if (Map is { } m && m.Layers.All(l => l.Name != loaded.Layer) && m.Layers.Count > 0)
                loaded.Layer = m.Layers.FirstOrDefault(l => l.Name is "chao" or "ground" or "terreno")?.Name ?? m.Layers[0].Name;
            LoadCollisionShapes(loaded, path);
            Collision = loaded;
            _savedCollision = loaded.Clone();
            _collisionUndo.Clear();
            IsCollisionDirty = false;
            CollisionFailed = false;
            CollisionStatus = File.Exists(path) ? $"Lido de {CollisionPathText}" : $"Ainda sem arquivo: salvar cria {CollisionPathText}";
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
        if (Collision is not { } c || Map is not { } m) { CollisionStats = ""; return; }
        int full = 0, slopes = 0, layer = 0;
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
            {
                var shape = c.ShapeOf(m, x, y);
                if (shape == 1) full++;
                else if (shape > 1) slopes++;
                if (c.ShapeAt(x, y) != 0) layer++;
            }
        CollisionStats = $"{full} tiles de parede · {slopes} meio-bloco diagonal · {c.Add.Count} bloqueados à mão · {c.Remove.Count} liberados · {c.Boxes.Count} caixas"
                         + (c.ShapesPath is { } sp ? $"\nCamada de colisão do mapa: {Path.GetFileName(sp)} ({layer} tiles, barrancos)" : "\nSem camada de colisão gerada (<mapa>.colisao.csv)");
    }

    private void Touch()
    {
        IsCollisionDirty = _savedCollision is null || Collision is null || !Collision.SameAs(_savedCollision);
        UpdateCollisionStats();
        CollisionChanged?.Invoke();
    }

    private void PushCollisionUndo()
    {
        if (Collision is null) return;
        _collisionUndo.Push(Collision.Clone());
        if (_collisionUndo.Count > 200)
        {
            var keep = _collisionUndo.Take(150).Reverse().ToList();
            _collisionUndo.Clear();
            foreach (var k in keep) _collisionUndo.Push(k);
        }
    }

    // ------------------------------------------------------------------ canvas

    public void CollisionBegin(double px, double py, bool erase)
    {
        if (Map is not { } m || Collision is not { } c) return;
        int x = (int)Math.Floor(px / m.TileWidth), y = (int)Math.Floor(py / m.TileHeight);
        if (CollisionTool == CollisionTool.Box)
        {
            var hit = c.Boxes.LastOrDefault(b => b.Contains(px, py));
            var hitAny = c.Boxes.Any(b => b.Contains(px, py));
            if (erase)
            {
                if (hitAny)
                {
                    PushCollisionUndo();
                    c.Boxes.Remove(hit);
                    if (SelectedBox == hit) SelectedBox = null;
                    Touch();
                }
                return;
            }
            if (hitAny)
            {
                SelectedBox = hit;
                return;
            }
            SelectedBox = null;
            _boxFrom = (Snap(px), Snap(py));
            DraftBox = new CollisionBox(_boxFrom.Value.X, _boxFrom.Value.Y, 0, 0);
            _collisionDrag = true;
            CollisionChanged?.Invoke();
            return;
        }
        PushCollisionUndo();
        _collisionDrag = true;
        _collisionErase = erase;
        StampCollision(x, y);
    }

    public void CollisionMove(double px, double py)
    {
        if (!_collisionDrag || Map is not { } m) return;
        if (_boxFrom is { } from)
        {
            DraftBox = CollisionBox.Between(from.X, from.Y, Snap(px), Snap(py));
            CollisionChanged?.Invoke();
            return;
        }
        StampCollision((int)Math.Floor(px / m.TileWidth), (int)Math.Floor(py / m.TileHeight));
    }

    public void CollisionEnd()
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
        _collisionDrag = false;
        CollisionChanged?.Invoke();
    }

    /// <summary>Boxes snap to 2 px (pixel art at 16 px tiles: fine enough, easy to hit).</summary>
    private static int Snap(double v) => (int)Math.Round(v / 2) * 2;

    private void StampCollision(int cx, int cy)
    {
        if (Map is not { } m || Collision is not { } c) return;
        var size = Math.Max(1, BrushSize);
        var r0 = -(size - 1) / 2;
        var changed = false;
        for (var dy = 0; dy < size; dy++)
            for (var dx = 0; dx < size; dx++)
            {
                int x = cx + r0 + dx, y = cy + r0 + dy;
                if (!m.IsInside(x, y)) continue;
                changed |= CollisionTool switch
                {
                    CollisionTool.Reset => c.Reset(x, y),
                    CollisionTool.Free => c.SetSolid(m, x, y, _collisionErase),
                    _ => c.SetSolid(m, x, y, !_collisionErase),
                };
            }
        if (changed) Touch();
    }

    public void CollisionUndo()
    {
        if (_collisionUndo.Count == 0) return;
        Collision = _collisionUndo.Pop();
        SelectedBox = null;
        Touch();
    }

    public void CollisionKey(CollisionTool tool) => CollisionTool = tool;

    public void CollisionEscape()
    {
        if (DraftBox is not null || SelectedBox is not null)
        {
            DraftBox = null;
            SelectedBox = null;
            _boxFrom = null;
            CollisionChanged?.Invoke();
            return;
        }
        IsCollisionMode = false;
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
    private void SetCollisionTool(string? tool)
    {
        if (Enum.TryParse<CollisionTool>(tool, out var t)) CollisionTool = t;
    }

    [RelayCommand]
    private void UndoCollision() => CollisionUndo();

    [RelayCommand]
    private void SetCollisionMode(string? mode) => IsCollisionMode = mode == "collision";

    [RelayCommand(CanExecute = nameof(IsCollisionDirty))]
    private void DiscardCollision() => ReloadCollision();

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
            await Task.Run(() => snapshot.Save(path, m));
            _savedCollision = snapshot;
            Touch();
            CollisionFailed = false;
            CollisionStatus = $"Salvo em {CollisionPathText} · {DateTime.Now:HH:mm}";
            _session.AddAppChange($"Colisão salva no jogo · {CollisionPathText}",
                $"O usuário editou a colisão do mapa à mão no editor de colisão e salvou em {CollisionPathText} ({CollisionStats}). "
                + "Formato: layer + solidChars = regra do chão; add/remove = tiles [x,y] bloqueados/liberados; boxes = [x,y,w,h] em pixels do mundo. "
                + "Não sobrescreva esse arquivo sem o usuário pedir.");
        }
        catch (Exception ex)
        {
            CollisionFailed = true;
            CollisionStatus = "Falhou ao salvar: " + ex.Message;
        }
    }
}
