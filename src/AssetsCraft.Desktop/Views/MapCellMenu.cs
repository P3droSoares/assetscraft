using Avalonia;
using Avalonia.Controls;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>Right click on a map cell: edit its tile (this cell or every cell using it), paint with it, quote it.</summary>
internal static class MapCellMenu
{
    /// <param name="afterOpenStudio">Called when a studio conversation is being opened (the big window closes).</param>
    public static void Show(MapCanvas canvas, ProjectViewModel vm, int x, int y, Point at, Action? afterOpenStudio = null)
    {
        if (vm.CellInfo(x, y) is not { } info) return;
        var menu = new MenuFlyout { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem { Header = info.Title, IsEnabled = false });
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Editar só este tile…", "Abre o estúdio de tile numa conversa nova: o desenho novo vale só para esta célula", async () =>
        {
            afterOpenStudio?.Invoke();
            await vm.EditTileAsync(x, y, allCells: false);
        }));
        menu.Items.Add(Item($"Editar todos os iguais ({info.Uses} células)…", "Abre o estúdio de tile: a arte nova troca este tile em todo o mapa", async () =>
        {
            afterOpenStudio?.Invoke();
            await vm.EditTileAsync(x, y, allCells: true);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Pintar com este", "Abre a aba de pintura com este terreno/tile como pincel", () => { vm.PaintWith(x, y); vm.OpenToolCommand.Execute("paint"); return Task.CompletedTask; }));
        menu.Items.Add(Item("Usar no pedido", "Cita esta célula na mensagem", () => { vm.QuoteCell(x, y); return Task.CompletedTask; }));
        menu.ShowAt(canvas, showAtPointer: true);
    }

    private static MenuItem Item(string header, string tip, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        ToolTip.SetTip(item, tip);
        item.Click += async (_, _) => await action();
        return item;
    }
}
