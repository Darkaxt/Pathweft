using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using CsvHelper;
using Microsoft.Win32;

namespace FileExplorer;

internal sealed record SecurityRule(string Id,string Category,string Name,string Method,string Argument,string Path,string Item,string DcpPath,string DcpItem,
    string Default,string Recommended,string Operator,string Severity,int Line);
internal sealed record SecurityFinding(string Id,string Category,string Name,string Severity,string Target,string Operator,string Recommended,string Current,
    bool WindowsDefault,string Result,int Line);

// Security check (MAINT-40): HardeningKitty's main machine list (scip ag, MIT, vendor/HardeningKitty) is
// evaluated read-only; values the caller cannot read are reported, never guessed. Applying a recommended registry
// value (MAINT-90) goes through Maintenance.ApplyRegistry and its journal, never from here.
internal static class MaintenanceSecurity
{
    internal const string Met="Met",NotMet="Not met",NeedsAdmin="Needs administrator access",Unavailable="Not available";
    internal static readonly string[] Evaluated=["Registry","RegistryList","service","WindowsOptionalFeature","ScheduledTask","MpComputerStatus","MpPreference","MpPreferenceAsr","MpPreferenceExclusion","BitLockerVolume"];
    internal const string ResourceName="FileExplorer.SecurityChecks.csv";

    internal static SecurityRule[] Rules(Stream source=null)
    {
        using var stream=source??Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)??throw new FileNotFoundException("The security check list is missing from this build");
        using var reader=new StreamReader(stream);using var csv=new CsvReader(reader,CultureInfo.InvariantCulture);
        csv.Read();csv.ReadHeader();var rules=new List<SecurityRule>();
        while(csv.Read())
        {
            string F(string name)=>csv.GetField(name)??"";
            rules.Add(new(F("ID"),F("Category"),F("Name"),F("Method"),F("MethodArgument"),F("RegistryPath"),F("RegistryItem"),F("RegistryPathDCP"),F("RegistryItemIntune"),
                F("DefaultValue"),F("RecommendedValue"),F("Operator"),F("Severity"),csv.Parser.RawRow));
        }
        return rules.ToArray();
    }
    // Methods that need tools Pathweft does not run (audit/security policy export, user rights, firewall, mitigations, CIM, bcdedit).
    // MAINT-90: the embedded list, read once; a row is addressed by its line ("security:<line>").
    internal static readonly Lazy<SecurityRule[]> List=new(()=>Rules());
#if DEBUG
    internal static SecurityRule FixtureForVerification;
#endif
    internal static SecurityRule RuleAt(int line)
    {
#if DEBUG
        if(FixtureForVerification is {} fixture&&fixture.Line==line)return fixture;
#endif
        return List.Value.FirstOrDefault(r=>r.Line==line)??throw new ArgumentException("Unknown security check row");
    }
    // Pathweft applies a recommendation only where it is one registry value with an exact target (=, >=, <= or "= or 0").
    internal static bool Applicable(SecurityRule rule)=>rule.Method=="Registry"&&rule.Item.Length>0&&rule.Item!="*"&&rule.Recommended.Trim().Length>0&&rule.Recommended!="*"&&
        (rule.Path.StartsWith("HKLM:\\",StringComparison.OrdinalIgnoreCase)||rule.Path.StartsWith("HKCU:\\",StringComparison.OrdinalIgnoreCase))&&rule.Operator is "=" or ">=" or "<=" or "=|0";
    internal static RegistryEdit[] Edits(SecurityRule rule)
    {
        if(!Applicable(rule))throw new InvalidOperationException("Pathweft does not apply this check; change it in Windows");
        string hive=rule.Path.StartsWith("HKLM:",StringComparison.OrdinalIgnoreCase)?"HKEY_LOCAL_MACHINE":"HKEY_CURRENT_USER",sub=rule.Path[(rule.Path.IndexOf(":\\",StringComparison.Ordinal)+2)..];
        var existing=new RegistryEdit(hive,sub,rule.Item,RegistryValueKind.DWord,default,true).Read();
        string value=rule.Recommended.Trim();bool number=long.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out long n)&&n>=0;
        var kind=existing.Exists&&existing.Kind is RegistryValueKind.DWord or RegistryValueKind.QWord or RegistryValueKind.String or RegistryValueKind.ExpandString?existing.Kind
            :number?(n>uint.MaxValue?RegistryValueKind.QWord:RegistryValueKind.DWord):RegistryValueKind.String;
        if(kind==RegistryValueKind.DWord&&(!number||n>uint.MaxValue))kind=number?RegistryValueKind.QWord:RegistryValueKind.String;
        if(kind==RegistryValueKind.QWord&&!number)kind=RegistryValueKind.String;
        var element=kind switch
        {
            RegistryValueKind.DWord=>System.Text.Json.JsonSerializer.SerializeToElement((int)(uint)n),
            RegistryValueKind.QWord=>System.Text.Json.JsonSerializer.SerializeToElement(n),
            _=>System.Text.Json.JsonSerializer.SerializeToElement(value)
        };
        return [new RegistryEdit(hive,sub,rule.Item,kind,element,true)];
    }
    internal static Dictionary<string,int> NotEvaluated(SecurityRule[] rules)=>rules.Where(r=>!Evaluated.Contains(r.Method)).GroupBy(r=>r.Method).ToDictionary(g=>g.Key,g=>g.Count());
    // The embedded list never changes while Pathweft runs, so the description counts it once.
    internal static readonly Lazy<int> NotEvaluatedCount=new(()=>NotEvaluated(Rules()).Values.Sum());

    internal static SecurityFinding[] Check(CancellationToken cancel=default)
    {
        var rules=Rules();var defender=new Lazy<Wmi>(()=>Wmi.Query(@"root\Microsoft\Windows\Defender","SELECT * FROM MSFT_MpPreference"));
        var status=new Lazy<Wmi>(()=>Wmi.Query(@"root\Microsoft\Windows\Defender","SELECT * FROM MSFT_MpComputerStatus"));
        var bitlocker=new Lazy<Wmi>(()=>Wmi.Query(@"root\CIMV2\Security\MicrosoftVolumeEncryption","SELECT * FROM Win32_EncryptableVolume WHERE DriveLetter='"+(Environment.GetEnvironmentVariable("SystemDrive")??"C:")+"'"));
        var features=new Lazy<Wmi>(()=>Wmi.Query(@"root\CIMV2","SELECT Name,InstallState FROM Win32_OptionalFeature"));
        var findings=new List<SecurityFinding>();
        foreach(var rule in rules.Where(r=>Evaluated.Contains(r.Method)))
        {
            cancel.ThrowIfCancellationRequested();
            Reading value;
            try
            {
                value=rule.Method switch
                {
                    "Registry"=>Registry(rule),"RegistryList"=>RegistryList(rule),"service"=>Service(rule.Argument),
                    "WindowsOptionalFeature"=>Feature(features.Value,rule.Argument),"ScheduledTask"=>ScheduledTask(rule.Argument),
                    "MpComputerStatus"=>Property(status.Value,rule.Argument),"MpPreference"=>Property(defender.Value,rule.Argument),
                    "MpPreferenceAsr"=>Asr(defender.Value,rule.Argument),"MpPreferenceExclusion"=>Exclusion(defender.Value,rule.Argument),
                    "BitLockerVolume"=>BitLocker(bitlocker.Value,rule.Argument),_=>throw new InvalidOperationException()
                };
            }
            catch(Exception error)when(error is UnauthorizedAccessException or System.Security.SecurityException||error is COMException com&&(uint)com.HResult==0x80041003)
            {value=new(null,false,NeedsAdmin);}
            catch(Exception error)when(error is COMException or IOException or InvalidCastException or ArgumentException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {value=new(null,false,Unavailable);}
            findings.Add(Evaluate(rule,value));
        }
        return findings.ToArray();
    }
    // Current value, whether it came from the list's Windows default, or a reason it could not be read.
    internal sealed record Reading(string Value,bool WindowsDefault=false,string Problem=null);
    internal static SecurityFinding Evaluate(SecurityRule rule,Reading reading)
    {
        string target=Target(rule);
        if(reading.Problem!=null)return new(rule.Id,rule.Category,rule.Name,rule.Severity,target,rule.Operator,rule.Recommended,reading.Problem,false,reading.Problem,rule.Line);
        string current=reading.Value??(rule.Default.Length>0?rule.Default:null);bool windowsDefault=reading.Value==null&&current!=null;
        if(current==null)return new(rule.Id,rule.Category,rule.Name,rule.Severity,target,rule.Operator,rule.Recommended,"Not configured",false,NotMet,rule.Line);
        return new(rule.Id,rule.Category,rule.Name,rule.Severity,target,rule.Operator,rule.Recommended,current,windowsDefault,Compare(current,rule.Operator,rule.Recommended)?Met:NotMet,rule.Line);
    }
    internal static bool Compare(string current,string op,string recommended)
    {
        // Something absent cannot run: a missing service or task meets a "Disabled" recommendation.
        if(op=="="&&recommended.Equals("Disabled",StringComparison.OrdinalIgnoreCase)&&current is "Not installed" or "Not present")return true;
        bool numbers=double.TryParse(current,NumberStyles.Float,CultureInfo.InvariantCulture,out double a)&double.TryParse(recommended,NumberStyles.Float,CultureInfo.InvariantCulture,out double b);
        bool equal=numbers?a==b:string.Equals(current.Trim(),recommended.Trim(),StringComparison.OrdinalIgnoreCase);
        return op switch
        {
            "="=>equal,"!="=>!equal,
            ">="=>numbers&&a>=b,"<="=>numbers&&a<=b,
            "contains"=>current.Contains(recommended,StringComparison.OrdinalIgnoreCase),
            "=|0"=>equal||current.Trim()=="0",
            _=>false
        };
    }
    static string Target(SecurityRule rule)=>rule.Method switch
    {
        "Registry"=>rule.Path+"\\"+rule.Item,"RegistryList"=>rule.Path+" (list contains "+rule.Item+")",
        "service"=>"Service "+rule.Argument+" startup type","WindowsOptionalFeature"=>"Windows optional feature "+rule.Argument,
        "ScheduledTask"=>"Scheduled task "+rule.Argument,"MpPreferenceAsr"=>"Microsoft Defender attack surface reduction rule "+rule.Argument,
        "BitLockerVolume"=>"BitLocker system drive "+rule.Argument,_=>"Microsoft Defender "+rule.Argument
    };

    static RegistryKey Open(string path,out string sub)
    {
        int colon=path.IndexOf(":\\",StringComparison.Ordinal);if(colon<0)throw new ArgumentException("Unsupported registry path");
        sub=path[(colon+2)..];
        return RegistryKey.OpenBaseKey(path[..colon].ToUpperInvariant() switch{"HKLM"=>RegistryHive.LocalMachine,"HKCU"=>RegistryHive.CurrentUser,_=>throw new ArgumentException("Unsupported registry hive")},RegistryView.Registry64);
    }
    static string Text(object value)=>value switch{null=>null,string[] list=>string.Join(";",list),byte[] bytes=>Convert.ToHexString(bytes),int number=>((uint)number).ToString(CultureInfo.InvariantCulture),_=>Convert.ToString(value,CultureInfo.InvariantCulture)};
    static string Value(string path,string item)
    {
        using var root=Open(path,out string sub);using var key=root.OpenSubKey(sub);
        return Text(key?.GetValue(item,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
    }
    // A policy delivered by device management lands in PolicyManager\current\device; HardeningKitty reads it there too.
    static Reading Registry(SecurityRule rule)=>new(Value(rule.Path,rule.Item)??(rule.DcpPath.Length>0&&rule.DcpItem.Length>0?Value(rule.DcpPath,rule.DcpItem):null));
    static Reading RegistryList(SecurityRule rule)
    {
        using var root=Open(rule.Path,out string sub);using var key=root.OpenSubKey(sub);
        if(key==null)return new(null);
        return new(key.GetValueNames().Select(n=>Text(key.GetValue(n))).Any(v=>string.Equals(v,rule.Item,StringComparison.OrdinalIgnoreCase))?rule.Item:"Not in list");
    }
    static Reading Service(string name)
    {
        using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+name);
        if(key==null)return new("Not installed");
        return new((key.GetValue("Start") as int?) switch{0=>"Boot",1=>"System",2=>"Automatic",3=>"Manual",4=>"Disabled",_=>"Unknown"});
    }
    static Reading Feature(Wmi wmi,string name)
    {
        var item=wmi.Items.FirstOrDefault(o=>string.Equals(wmi.Get(o,"Name") as string,name,StringComparison.OrdinalIgnoreCase));
        if(item==null)return new("Not present");
        return new(Convert.ToInt32(wmi.Get(item,"InstallState"),CultureInfo.InvariantCulture) switch{1=>"Enabled",2=>"Disabled",3=>"DisabledWithPayloadRemoved",_=>"Unknown"});
    }
    static Reading ScheduledTask(string name)
    {
        string state=null;
        using var session=new MaintenanceStartup.TaskSession();
        session.Each((task,_)=>{if(state==null&&string.Equals((string)task.Name,name,StringComparison.OrdinalIgnoreCase))state=(bool)task.Enabled?"Ready":"Disabled";},CancellationToken.None,(_,_)=>{});
        return new(state??"Not present");
    }
    static Reading Property(Wmi wmi,string name)
    {
        var item=wmi.Items.FirstOrDefault()??throw new IOException("Microsoft Defender is not available");
        object value=wmi.Get(item,name);
        return value is string text&&text.StartsWith("N/A",StringComparison.Ordinal)?new(null,false,NeedsAdmin):new(Text(value));
    }
    static Reading Asr(Wmi wmi,string id)
    {
        var item=wmi.Items.FirstOrDefault()??throw new IOException("Microsoft Defender is not available");
        var ids=wmi.Get(item,"AttackSurfaceReductionRules_Ids") as object[];var actions=wmi.Get(item,"AttackSurfaceReductionRules_Actions") as object[];
        if(ids==null||actions==null)return new(null);
        int index=Array.FindIndex(ids,x=>string.Equals(Convert.ToString(x,CultureInfo.InvariantCulture),id,StringComparison.OrdinalIgnoreCase));
        return new(index<0||index>=actions.Length?null:Convert.ToString(actions[index],CultureInfo.InvariantCulture));
    }
    // An exclusion list passes when it is empty; Defender hides exclusions from non-administrators.
    static Reading Exclusion(Wmi wmi,string name)
    {
        var item=wmi.Items.FirstOrDefault()??throw new IOException("Microsoft Defender is not available");
        var values=(wmi.Get(item,name) as object[])?.Select(x=>Convert.ToString(x,CultureInfo.InvariantCulture)).ToArray()??[];
        if(values.Any(v=>v!=null&&v.StartsWith("N/A",StringComparison.Ordinal)))return new(null,false,NeedsAdmin);
        return new(values.Length==0?"":string.Join(";",values));
    }
    static Reading BitLocker(Wmi wmi,string name)
    {
        var item=wmi.Items.FirstOrDefault()??throw new IOException("BitLocker is not available");
        object value=wmi.Get(item,name=="VolumeStatus"?"ConversionStatus":name);
        int number=Convert.ToInt32(value,CultureInfo.InvariantCulture);
        return new(name=="VolumeStatus"
            ?number switch{0=>"FullyDecrypted",1=>"FullyEncrypted",2=>"EncryptionInProgress",3=>"DecryptionInProgress",4=>"EncryptionPaused",5=>"DecryptionPaused",_=>"Unknown"}
            :number switch{0=>"None",1=>"Aes128Diffuser",2=>"Aes256Diffuser",3=>"Aes128",4=>"Aes256",5=>"Hardware",6=>"XtsAes128",7=>"XtsAes256",_=>"Unknown"});
    }

    // MAINT-86: why each evaluated setting is recommended (Pathweft's own text, SecurityRationale.tsv), by list ID.
    internal const string RationaleResource="FileExplorer.SecurityRationale.tsv";
    internal static readonly Lazy<Dictionary<string,string>> Why=new(()=>
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(RationaleResource)??throw new FileNotFoundException("The security check reasons are missing from this build");
        using var reader=new StreamReader(stream);var result=new Dictionary<string,string>(StringComparer.Ordinal);
        for(string line;(line=reader.ReadLine())!=null;)
        {
            int tab=line.IndexOf('\t');
            if(line.StartsWith('#')||tab<1)continue;
            result[line[..tab]]=line[(tab+1)..].Trim();
        }
        return result;
    });
    internal static string Reason(string id)=>Why.Value.GetValueOrDefault(id)??"";

    // MAINT-86: Windows' own description of a policy value, from the Group Policy templates installed with Windows
    // (%windir%\PolicyDefinitions, read only). The templates are indexed once; a template's strings load when first needed.
    static readonly Lazy<Dictionary<string,(string File,string Name,string Explain)>> Policies=new(IndexPolicies);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Dictionary<string,string>> policyStrings=new(StringComparer.OrdinalIgnoreCase);
    internal static string PolicyRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"PolicyDefinitions");
    static Dictionary<string,(string,string,string)> IndexPolicies()
    {
        var result=new Dictionary<string,(string,string,string)>(StringComparer.OrdinalIgnoreCase);
        if(!Directory.Exists(PolicyRoot))return result;
        foreach(string file in Directory.EnumerateFiles(PolicyRoot,"*.admx"))
        {
            try
            {
                var document=System.Xml.Linq.XDocument.Load(file);
                foreach(var policy in document.Descendants().Where(e=>e.Name.LocalName=="policy"))
                {
                    string key=(string)policy.Attribute("key")??"",name=Reference((string)policy.Attribute("displayName")),explain=Reference((string)policy.Attribute("explainText"));
                    if(explain==null)continue;
                    foreach(var element in policy.DescendantsAndSelf().Where(e=>e.Attribute("valueName")!=null))
                        result.TryAdd(((string)element.Attribute("key")??key)+"\\"+(string)element.Attribute("valueName"),(Path.GetFileNameWithoutExtension(file),name,explain));
                }
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException){}
        }
        return result;
        static string Reference(string text)=>text!=null&&text.StartsWith("$(string.",StringComparison.Ordinal)&&text.EndsWith(')')?text[9..^1]:null;
    }
    static Dictionary<string,string> Strings(string template)=>policyStrings.GetOrAdd(template,name=>
    {
        foreach(string culture in new[]{CultureInfo.CurrentUICulture.Name,"en-US"})
        {
            string path=Path.Combine(PolicyRoot,culture,name+".adml");
            try
            {
                if(!File.Exists(path))continue;
                var strings=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var item in System.Xml.Linq.XDocument.Load(path).Descendants().Where(e=>e.Name.LocalName=="string"))strings.TryAdd((string)item.Attribute("id")??"",item.Value);
                return strings;
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Xml.XmlException){}
        }
        return new();
    });
    // The policy's name in Group Policy and the opening paragraphs of its explanation, for a "HKLM:\path\value" target; null when no template describes it.
    internal static (string Name,string Text)? WindowsDescription(string target)
    {
        int colon=target.IndexOf(":\\",StringComparison.Ordinal);
        if(colon<0||!Policies.Value.TryGetValue(target[(colon+2)..],out var policy))return null;
        var strings=Strings(policy.File);
        if(!strings.TryGetValue(policy.Explain,out var explain)||string.IsNullOrWhiteSpace(explain))return null;
        var text=new System.Text.StringBuilder();
        foreach(string paragraph in explain.Replace("\r\n","\n").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            if(text.Length>0&&text.Length+paragraph.Length>520)break;
            if(text.Length>0)text.Append(' ');
            text.Append(paragraph);
        }
        return (strings.GetValueOrDefault(policy.Name??"")??"",text.ToString());
    }
    internal static void LoadDescriptions(){_=Why.Value;_=Policies.Value;}

    // Late-bound WMI scripting objects, like the Task Scheduler session; no WMI package is shipped.
    internal sealed class Wmi
    {
        internal object[] Items {get;private init;}=[];
        internal static Wmi Query(string ns,string query)
        {
            dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true));
            try
            {
                dynamic services=locator.ConnectServer(".",ns);dynamic set=services.ExecQuery(query);
                int count=set.Count;var items=new object[count];for(int i=0;i<count;i++)items[i]=set.ItemIndex(i);
                return new Wmi{Items=items};
            }
            finally{Marshal.ReleaseComObject(locator);}
        }
        internal object Get(object item,string name){dynamic value=((dynamic)item).Properties_.Item(name);return value.Value;}
    }
}
