using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AssetsCraft.Core.Sessions;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// The single "working" line shown while Claude runs: instead of one row per tool call in the history,
/// a phrase that follows what it is doing (taken from the latest tool) and changes every few seconds.
/// </summary>
public sealed partial class ProjectViewModel
{
    [ObservableProperty] private string _workingText = "Claude trabalhando…";
    [ObservableProperty] private string _workingDetail = "";

    private DispatcherTimer? _workingTimer;
    private DateTime _workingSince;
    private string[] _workingPhrases = Idle;
    private int _workingTick;
    private int _workingSteps;
    private string? _workingKey;

    private static readonly string[] Idle = ["Pensando…", "Planejando o próximo passo…", "Organizando as ideias…"];

    private void UpdateWorking(IReadOnlyList<ChatMessage> snapshot)
    {
        if (!IsBusy)
        {
            _workingTimer?.Stop();
            _workingKey = null;
            return;
        }

        // only the tools of the current turn (after the last user message)
        var lastUser = -1;
        for (var k = snapshot.Count - 1; k >= 0; k--)
            if (snapshot[k].Role == ChatRole.User) { lastUser = k; break; }
        var tools = snapshot.Skip(lastUser + 1).Where(m => m.Role == ChatRole.Tool).ToList();
        _workingSteps = tools.Count;

        var last = tools.LastOrDefault();
        var key = last is null ? "" : last.ToolUseId ?? last.Text;
        if (_workingTimer is null || !_workingTimer.IsEnabled)
        {
            _workingSince = DateTime.Now;
            _workingTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickWorking());
            _workingTimer.Start();
            _workingKey = null;
        }
        if (key != _workingKey)
        {
            _workingKey = key;
            _workingPhrases = last is null ? Idle : PhrasesFor(last);
            _workingTick = 0;
            WorkingText = _workingPhrases[0];
        }
        UpdateWorkingDetail();
    }

    private void TickWorking()
    {
        if (!IsBusy) { _workingTimer?.Stop(); return; }
        _workingTick++;
        if (_workingTick % 4 == 0) WorkingText = _workingPhrases[_workingTick / 4 % _workingPhrases.Length];
        UpdateWorkingDetail();
    }

    private void UpdateWorkingDetail()
    {
        var t = DateTime.Now - _workingSince;
        var time = t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}min {t.Seconds:00}s" : $"{t.Seconds}s";
        WorkingDetail = _workingSteps == 0 ? time : $"{time} · {_workingSteps} {(_workingSteps == 1 ? "passo" : "passos")}";
    }

    private string[] PhrasesFor(ChatMessage tool)
    {
        var name = tool.ToolName ?? "";
        var text = tool.Text ?? "";
        var thing = IsMap ? "o mapa" : "o sprite";
        bool Has(string s) => text.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (Has("map.mjs import")) return ["Lendo o mapa do jogo…", "Convertendo o mapa…", "Trazendo as camadas…"];
        if (Has("map.mjs render")) return ["Montando o mapa…", "Colocando os tiles…", "Desenhando as camadas…", "Exportando no formato do jogo…"];
        if (Has("map.mjs tiles")) return ["Olhando o tileset…", "Numerando os tiles…"];
        if (Has("map.mjs look")) return ["Conferindo de perto…", "Procurando emendas…"];
        if (Has("sprite.mjs render")) return ["Desenhando…", "Pintando os pixels…", "Gerando a folha de sprites…"];
        if (Has("sprite.mjs")) return ["Mexendo nos pixels…", "Ajustando a imagem…"];
        if (Has("npm") || Has("install")) return ["Preparando as ferramentas…"];

        var image = Has(".png") || Has(".jpg") || Has(".gif") || Has(".webp");
        switch (name)
        {
            case "Read" when image:
                return ["Olhando a imagem…", "Conferindo o resultado…", "Comparando com o estilo do jogo…"];
            case "Read" or "Grep" or "Glob" or "LS":
                return Has("references") || Has("code") || Has("game")
                    ? ["Lendo os arquivos do jogo…", "Estudando como o jogo faz…", "Procurando referências…"]
                    : ["Lendo os arquivos…", "Procurando detalhes…"];
            case "Write" or "Edit" or "MultiEdit":
                return Has(".rules.js") ? ["Escrevendo as regras do mapa…", "Traduzindo o código do jogo…"]
                    : Has(".map.json") ? ["Escrevendo o mapa…", "Ajustando as camadas…"]
                    : Has(".sprite.json") ? ["Escrevendo o sprite…", "Ajustando os quadros…"]
                    : [$"Escrevendo {thing}…", "Salvando as mudanças…"];
            case "Bash" when Has("cat ") || Has("head") || Has("grep") || Has("ls ") || Has("find "):
                return ["Lendo os arquivos do jogo…", "Procurando referências…"];
            case "TodoWrite":
                return ["Planejando os passos…"];
            case "WebSearch" or "WebFetch":
                return ["Pesquisando referências…"];
            default:
                return [IsMap ? "Trabalhando no mapa…" : "Trabalhando no sprite…", "Quase lá…", "Mais um pouco…"];
        }
    }
}
