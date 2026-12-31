using System.Diagnostics;

namespace Monetail.WinUI.Smoke;

internal sealed record SmokeScenario(string Name, string Suite, Func<Task> Run);
internal sealed record SmokeScenarioResult(string Name, string Suite, bool Passed, double ElapsedMilliseconds, int Checks);

/// <summary>既存のシナリオを選択・計測するだけ。確認内容・再試行・タイムアウトは変更しない。</summary>
internal static class SmokeScenarioExecution
{
    internal static SmokeScenario[] Select(SmokeScenario[] catalog, string[] arguments)
    {
        var index = Array.IndexOf(arguments, "--scenario");
        var suites = new[] { "transfer-editor", "master-editors", "existing", "record-lists", "receipt-editor", "receipt-history" }
            .Where(suite => arguments.Contains($"--{suite}-only")).ToArray();
        if (arguments.Count(a => a == "--scenario") > 1 || suites.Length > 1 ||
            index >= 0 && (suites.Length != 0 || arguments.Contains("--list-scenarios")))
            throw new ArgumentException("シナリオ指定とスイート指定は併用できません。");
        if (index >= 0)
        {
            if (index + 1 >= arguments.Length || !catalog.Any(s => s.Name == arguments[index + 1]))
                throw new ArgumentException("不正なシナリオ名です。--list-scenariosで確認してください。");
            return catalog.Where(s => s.Name == arguments[index + 1]).ToArray();
        }
        return suites.Length == 0 ? catalog : catalog.Where(s => s.Suite == suites[0]).ToArray();
    }

    internal static async Task RunAsync(SmokeScenario scenario, Func<int> checkCount, Action<SmokeScenarioResult> record)
    {
        var before = checkCount(); var timer = Stopwatch.StartNew(); var passed = false;
        try { await scenario.Run(); passed = true; }
        finally
        {
            timer.Stop();
            record(new(scenario.Name, scenario.Suite, passed, timer.Elapsed.TotalMilliseconds, checkCount() - before));
        }
    }
}
