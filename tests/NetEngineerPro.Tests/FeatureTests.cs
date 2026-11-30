using NetEngineerPro.AI;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Reporting;
using NetEngineerPro.Topology;
using Xunit;

namespace NetEngineerPro.Tests;

public class FeatureTests
{
    [Fact]
    public async Task Topology_from_lldp_and_redundant_link()
    {
        var env = new TestEnv();
        await env.DiscoverAndPollAsync(2);
        var g = await new TopologyBuilder(env.Store).BuildAsync(env.Project.Id);
        Assert.Equal(7, g.Nodes.Count(n => n.Managed));
        Assert.Contains(g.Edges, e => e.Confirmed && g.Node(e.From)!.Name.StartsWith("CORE") && g.Node(e.To)!.Name.StartsWith("DIST") || g.Node(e.To)!.Name.StartsWith("CORE") && g.Node(e.From)!.Name.StartsWith("DIST"));
        Assert.Contains(g.Edges, e => e.State == LinkState.Redundant);
        Assert.Contains(g.Edges, e => e.State == LinkState.Congested);
        Assert.Contains(g.Nodes, n => n.Kind == NodeKind.AccessPoint);
        var withEndpoints = await new TopologyBuilder(env.Store).BuildAsync(env.Project.Id, includeEndpoints: true);
        Assert.True(withEndpoints.Nodes.Count > g.Nodes.Count + 30);
        TopologyBuilder.Layout(g, 1200);
        Assert.All(g.Nodes, n => Assert.True(n.X > 0 && n.Y > 0));
    }

    [Fact]
    public async Task Path_finder_between_endpoints_on_different_switches()
    {
        var env = new TestEnv();
        await env.DiscoverAndPollAsync(2);
        var macs = await env.Store.GetMacEntriesAsync(env.Project.Id);
        var devs = await env.Store.GetDevicesAsync(env.Project.Id);
        var a = macs.First(m => m.DeviceId == devs.First(d => d.Hostname == "ACC-AR-02").Id && !m.OnUplink && m.PortName == "13");
        var b = macs.First(m => m.DeviceId == devs.First(d => d.Hostname == "ACC-HW-01").Id && !m.OnUplink && m.PortName == "GigabitEthernet0/0/9");
        var r = await new PathFinder(env.Store).FindAsync(env.Project.Id, a.Mac, b.Mac);
        Assert.True(r.Complete, string.Join("; ", r.Missing));
        var names = r.Hops.Select(h => h.Node.Name).ToList();
        Assert.Contains("ACC-AR-02", names); Assert.Contains("DIST-CS-01", names); Assert.Contains("CORE-HW-01", names); Assert.Contains("ACC-HW-01", names);
        Assert.Contains(r.RiskPoints, x => x.Contains("Congested"));
        var none = await new PathFinder(env.Store).FindAsync(env.Project.Id, "203.0.113.9", b.Mac);
        Assert.False(none.Complete);
        Assert.NotEmpty(none.Missing);
    }

    [Fact]
    public async Task Assistant_answers_from_collected_data()
    {
        var env = new TestEnv();
        await env.DiscoverAndPollAsync(2);
        var off = await env.AddManualAsync("198.18.30.3", Vendor.Netgear, "ACC-NG-02");
        await env.Poller.PollAsync(off, NetEngineerPro.Core.Vendors.CollectionScope.Fast);
        var ai = new NetEngineerAssistant(env.Store, env.Engine);
        var a1 = await ai.AskAsync(env.Project, "Which switches are offline?");
        Assert.Contains("ACC-NG-02", string.Join("\n", a1.Facts));
        var a2 = await ai.AskAsync(env.Project, "Why is ACC-HW-01 GigabitEthernet0/0/17 down?");
        Assert.Contains("GigabitEthernet0/0/17", a2.Summary);
        Assert.NotEmpty(a2.MissingInformation); // no cable test yet
        var a3 = await ai.AskAsync(env.Project, "Which ports have excessive CRC errors?");
        Assert.Contains("1/0/10", string.Join("\n", a3.Facts));
        var a4 = await ai.AskAsync(env.Project, "Find available ports in VLAN 1");
        Assert.NotEmpty(a4.Facts);
        var a5 = await ai.AskAsync(env.Project, "Generate a network health report");
        Assert.Contains("health score", a5.Summary);
        var a6 = await ai.AskAsync(env.Project, "tell me a joke");
        Assert.NotEmpty(a6.NextSteps); // falls back to supported questions, invents nothing
    }

    [Fact]
    public async Task All_reports_build_and_render()
    {
        var env = new TestEnv();
        await env.DiscoverAndPollAsync(2);
        await new NetEngineerPro.Diagnostics.HealthScanner(env.Store, env.Engine).ScanAsync(env.Project.Id);
        var b = new ReportBuilder(env.Store, env.Engine);
        foreach (var k in Enum.GetValues<ReportKind>())
        {
            var doc = await b.BuildAsync(env.Project, k, user: "test");
            var html = ReportRenderers.Html(doc);
            Assert.Contains("SIMULATED DATA", html);
            Assert.True(doc.Sections.Count > 0, k.ToString());
            Assert.NotNull(ReportRenderers.Csv(doc));
        }
        var (d, p) = await env.PortAsync("ACC-CS-02", "GigabitEthernet1/0/9");
        var rep = await env.Workflow.RunAsync(d, p, new NetEngineerPro.Diagnostics.DiagnoseOptions(), (s, x) => Task.FromResult(true), null, "test");
        var port = ReportBuilder.PortReport(rep, env.Project);
        Assert.Contains("Shorted cable pair", ReportRenderers.Html(port));
    }
}
