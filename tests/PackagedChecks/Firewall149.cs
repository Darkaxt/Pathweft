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
        // NET-25: the GlassWire migration plan computed from the same read, without changing anything; counts only.
        var plan=Call(Type("FirewallMigration"),null,"Plan",state);
        int Field(string name)=>plan.GetType().GetField(name,Flags).GetValue(plan) is Array a?a.Length:(int)plan.GetType().GetField(name,Flags).GetValue(plan);
        int glassWire=Field("GlassWire"),removes=Field("Removes"),creates=Field("Creates"),left=Field("Left");
        int groupRules=rules.Cast<object>().Count(r=>string.Equals((string)Get(r,"Group"),"GlassWire",StringComparison.OrdinalIgnoreCase));
        Check(glassWire==groupRules&&removes+left<=glassWire&&creates<=removes&&Field("Missing")+Field("Disabled")+Field("Redundant")<=removes,
            $"Delivered GlassWire migration plan computed read-only: {glassWire} GlassWire rules, {removes} to remove, {creates} Pathweft rules to keep their effect, {left} left in place");
    }
}
