sealed partial class PackageProbe
{
    // NET-22: the delivered Protect optimizer reads this host's Windows Firewall rules read-only; counts only.
    void VerifyFirewall149()
    {
        var type=Type("FirewallState");
        var source=(Delegate)type.GetField("Source",Flags).GetValue(null);
        var state=source.DynamicInvoke();
        var rules=(Array)Get(state,"Rules");
        Check(Get(state,"Error")==null&&rules.Length>0,"Delivered Protect reads this host's Windows Firewall rules read-only ("+rules.Length+" rules)");
        var report=Call(type,state,"Report");
        Check((int)report.GetType().GetField("Total",Flags).GetValue(report)==rules.Length,"Delivered Rules report counts every rule read");
    }
}
