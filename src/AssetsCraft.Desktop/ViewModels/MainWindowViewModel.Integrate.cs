using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>"Integrar mapa assado": one-time change in the game's code so it draws the ground baked here.</summary>
public sealed partial class MainWindowViewModel
{
    private readonly GameIntegrator _integrator = new();
    private bool _integratorHooked;
    private bool _integrateQueued;
    private int _integrationCheck;

    [ObservableProperty] private bool _isIntegrating;
    [ObservableProperty] private bool _isBakedIntegrated;
    [ObservableProperty] private bool _integrateFailed;
    [ObservableProperty] private string _integrateText = "";
    [ObservableProperty] private string _integrateLog = "";

    public string IntegrateLabel => IsIntegrating ? "Integrando…" : IsBakedIntegrated ? "Mapa assado integrado ✓" : "Integrar mapa assado";
    public string IntegrateTip => IsBakedIntegrated
        ? "O jogo já desenha o chão assado. Clique para conferir ou consertar a integração."
        : "Ajusta o código do jogo (uma vez só) para desenhar o mapa igual ao preview daqui";
    public bool HasIntegrateLog => IntegrateLog.Length > 0;

    partial void OnIsIntegratingChanged(bool value) => NotifyIntegrateLabels();
    partial void OnIsBakedIntegratedChanged(bool value) => NotifyIntegrateLabels();
    partial void OnIntegrateLogChanged(string value) => OnPropertyChanged(nameof(HasIntegrateLog));

    private void NotifyIntegrateLabels()
    {
        OnPropertyChanged(nameof(IntegrateLabel));
        OnPropertyChanged(nameof(IntegrateTip));
        IntegrateBakedCommand.NotifyCanExecuteChanged();
        CancelIntegrateCommand.NotifyCanExecuteChanged();
        RunGameCommand.NotifyCanExecuteChanged();
    }

    private bool CanIntegrate() => HasGame && !IsIntegrating && !IsGameBuilding;
    private bool CanCancelIntegrate() => IsIntegrating;

    [RelayCommand(CanExecute = nameof(CanIntegrate))]
    private async Task IntegrateBaked()
    {
        if (ActiveGame is not { } game || Confirm is null) return;
        var ok = await Confirm(
            IsBakedIntegrated ? "Conferir a integração do mapa assado?" : "Integrar o mapa assado no jogo?",
            $"O Claude vai alterar o código de “{game.Name}” (uma vez só) para o jogo desenhar o chão exatamente como o " +
            "preview daqui, em vez de montar as bordas pelo .txt.\n\n" +
            "• mexe no .csproj, na leitura do mapa e no desenho do chão; cria um BakedGround.cs\n" +
            "• não mexe nos mapas nem nas imagens, e não faz commit — dá para desfazer pelo git\n" +
            "• termina compilando o jogo; leva alguns minutos\n\n" +
            "Depois: envie o mapa com o export baked e use Reabrir jogo.",
            "Integrar");
        if (!ok) return;

        HookIntegrator();
        if (IsGameRunning) _runner.Stop(game);
        await _integrator.IntegrateBakedAsync(game, _options.Claude);
        await RefreshIntegrationAsync();
    }

    [RelayCommand(CanExecute = nameof(CanCancelIntegrate))]
    private void CancelIntegrate() => _integrator.Cancel();

    private void HookIntegrator()
    {
        if (_integratorHooked) return;
        _integratorHooked = true;
        _integrator.Changed += () =>
        {
            if (_integrateQueued) return;
            _integrateQueued = true;
            Dispatcher.UIThread.Post(RefreshIntegrator, DispatcherPriority.Background);
        };
    }

    private void RefreshIntegrator()
    {
        _integrateQueued = false;
        IsIntegrating = _integrator.IsBusy;
        IntegrateFailed = _integrator.State == GameIntegrationState.Failed;
        IntegrateText = _integrator.Status;
        IntegrateLog = _integrator.Log;
    }

    /// <summary>Looks in the game's code whether the baked ground is already wired (file scan, off the UI thread).</summary>
    private async Task RefreshIntegrationAsync()
    {
        var check = ++_integrationCheck;
        var game = ActiveGame;
        var integrated = game is not null && await Task.Run(() => GameIntegrator.IsBakedIntegrated(game));
        if (check == _integrationCheck) IsBakedIntegrated = integrated;
    }

    /// <summary>Another game was selected: its own integration state, the previous run's text is dropped.</summary>
    private void ResetIntegrationView()
    {
        if (!IsIntegrating)
        {
            IntegrateText = "";
            IntegrateLog = "";
            IntegrateFailed = false;
        }
        IntegrateBakedCommand.NotifyCanExecuteChanged();
        _ = RefreshIntegrationAsync();
    }
}
