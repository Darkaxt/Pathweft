using System.Runtime.InteropServices;

namespace FileExplorer;

// PC-25: Windows Firewall enforcement state, third-party Security Center provider lookup,
// and Protect row text/tooltips when Windows Firewall is off, managed elsewhere, or unknown.
internal static class FirewallEnforcement
{
    /// <summary>Reads the active third-party firewall name from Windows Security Center, if any.</summary>
    internal static string ReadThirdPartyFirewall()
    {
        object locator=null,services=null,items=null;
        try
        {
            var type=Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if(type==null)return null;
            locator=Activator.CreateInstance(type);
            dynamic loc=locator;
            services=loc.ConnectServer(".","root\\SecurityCenter2");
            dynamic svc=services;
            items=svc.ExecQuery("SELECT displayName, productState FROM FirewallProduct");
            foreach(dynamic item in (System.Collections.IEnumerable)items)
            {
                try
                {
                    int state=(int)item.productState;
                    string name=(string)item.displayName??"";
                    // Bits 12..15 == 1 indicates the product is enabled/active.
                    if(((state>>12)&0xF)==1&&!string.IsNullOrWhiteSpace(name)
                        &&!name.Contains("Windows Firewall",StringComparison.OrdinalIgnoreCase)
                        &&!name.Contains("Windows Defender",StringComparison.OrdinalIgnoreCase))
                        return name.Trim();
                }
                finally{if(item!=null&&Marshal.IsComObject(item))Marshal.ReleaseComObject(item);}
            }
        }
        catch(Exception error)when(error is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException){}
        finally
        {
            if(items!=null&&Marshal.IsComObject(items))Marshal.FinalReleaseComObject(items);
            if(services!=null&&Marshal.IsComObject(services))Marshal.FinalReleaseComObject(services);
            if(locator!=null&&Marshal.IsComObject(locator))Marshal.FinalReleaseComObject(locator);
        }
        return null;
    }

    /// <summary>True only when Windows Firewall is known to be off for the active profile(s) or replaced by another firewall program.</summary>
    internal static bool Inactive(int currentProfiles,int? enabledProfiles,string managedBy)
    {
        if(!string.IsNullOrWhiteSpace(managedBy))return true;
        if(enabledProfiles is not {} enabled)return false;
        int mask=currentProfiles==0?FirewallRule.All:currentProfiles&FirewallRule.All;
        return (enabled&mask)!=mask;
    }

    internal static string Notice(int currentProfiles,int? enabledProfiles,string managedBy)
    {
        if(!string.IsNullOrWhiteSpace(managedBy))return $"Windows Firewall is managed by {managedBy}";
        if(enabledProfiles is not {} enabled)return "Windows Firewall state is unknown";
        int mask=currentProfiles==0?FirewallRule.All:currentProfiles&FirewallRule.All;
        if((enabled&mask)!=mask)return "Windows Firewall is off";
        return null;
    }

    internal static string PillText((long App,bool Present)[] own,FirewallRule[] foreign,ProtectExtra[] extra,bool byDefault,bool inactive)
    {
        var kept=extra.Where(x=>x.Block).ToArray();
        bool hasRule=own.Length>0||foreign.Length>0||kept.Length>0;
        if(inactive)
        {
            if(!hasRule)return "No rule";
            if(own.Length>0)return "Block rule";
            int mask=foreign.Aggregate(kept.Aggregate(0,(m,x)=>m|(x.Profiles==0?FirewallRule.All:x.Profiles&FirewallRule.All)),(m,r)=>m|r.ProfileMask);
            return mask==FirewallRule.All?"Block rule":"Block rule: "+FirewallState.ProfileText(mask);
        }
        if(own.Length>0)return "Blocked";
        if(foreign.Length==0&&kept.Length==0)return byDefault?"Blocked":"Allowed";
        int activeMask=foreign.Aggregate(kept.Aggregate(0,(m,x)=>m|(x.Profiles==0?FirewallRule.All:x.Profiles&FirewallRule.All)),(m,r)=>m|r.ProfileMask);
        return activeMask==FirewallRule.All?"Blocked":"Blocked: "+FirewallState.ProfileText(activeMask);
    }

    internal static string InactiveTip(string notice,string dir,bool hasRule)=>
        hasRule?$"{notice}. A {dir} block rule exists in Windows Firewall, but it is not enforcing traffic on this network."
        :$"{notice}. No {dir} block rule is set in Windows Firewall.";
}
