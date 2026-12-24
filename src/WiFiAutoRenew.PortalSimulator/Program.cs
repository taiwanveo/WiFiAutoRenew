using WiFiAutoRenew.PortalSimulator;

// 本機模擬入口，供手動或端對端驗證使用。只監聽 127.0.0.1，帳密為示範值 demo / demo-pass。
// 用法：dotnet run --project src/WiFiAutoRenew.PortalSimulator -- [port] [sessionSeconds]
var port = args.Length > 0 ? int.Parse(args[0]) : 18080;
var seconds = args.Length > 1 ? int.Parse(args[1]) : 60;

await using var portal = await SimulatedPortal.StartAsync(
    new PortalScenario { SessionSeconds = seconds, PortalOrigin = $"http://127.0.0.1:{port}" }, port);
Console.WriteLine($"Simulated portal: http://127.0.0.1:{portal.Port}  probe: http://localhost:{portal.Port}/connecttest.txt  session: {seconds}s");

var stop = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
var seen = 0;
while (await Task.WhenAny(stop.Task, Task.Delay(500)) != stop.Task)
{
    var submissions = portal.Submissions.ToArray();
    foreach (var submission in submissions.Skip(seen))
    {
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} submission vlan_id={submission.Fields.GetValueOrDefault("vlan_id")} cookie={submission.HasCookie} accepted={portal.Authenticated}");
    }

    seen = submissions.Length;
}
