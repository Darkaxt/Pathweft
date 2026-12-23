using System.Globalization;
using System.Xml;

namespace FileExplorer;

// LN-20 (docs/LENOVO.md): three-valued rule evaluator for Lenovo Vantage package XML.
// Ported from Lenovo Legion Toolkit (ab16eb1b) Detectors/Rules, extended with three-valued logic.
// Ruling: _ExternalDetection is Unknown (never downloaded or run); missing Dependencies is Unknown.
internal static class LenovoUpdateRules
{
    internal enum RuleValue { No, Yes, Unknown }

    internal static RuleValue Not(RuleValue v) => v switch
    {
        RuleValue.Yes => RuleValue.No,
        RuleValue.No => RuleValue.Yes,
        _ => RuleValue.Unknown,
    };

    internal static RuleValue And(IEnumerable<RuleValue> values)
    {
        bool any = false;
        bool hasUnknown = false;
        foreach (var v in values)
        {
            any = true;
            if (v == RuleValue.No) return RuleValue.No;
            if (v == RuleValue.Unknown) hasUnknown = true;
        }
        if (!any) return RuleValue.Unknown;
        return hasUnknown ? RuleValue.Unknown : RuleValue.Yes;
    }

    internal static RuleValue Or(IEnumerable<RuleValue> values)
    {
        bool any = false;
        bool hasUnknown = false;
        foreach (var v in values)
        {
            any = true;
            if (v == RuleValue.Yes) return RuleValue.Yes;
            if (v == RuleValue.Unknown) hasUnknown = true;
        }
        if (!any) return RuleValue.Unknown;
        return hasUnknown ? RuleValue.Unknown : RuleValue.No;
    }

    internal static LenovoPackageState Evaluate(XmlDocument document, LenovoMachineFacts facts)
    {
        var depsNode = document.SelectSingleNode("/Package/Dependencies");
        var depChildren = ElementChildren(depsNode);
        if (depChildren.Count == 0)
            return LenovoPackageState.Unknown;

        var deps = And(depChildren.Select(c => EvalNode(c, facts, detectInstall: false)));
        if (deps == RuleValue.No) return LenovoPackageState.NotApplicable;
        if (deps == RuleValue.Unknown) return LenovoPackageState.Unknown;

        var detectNode = document.SelectSingleNode("/Package/DetectInstall");
        var detectChildren = ElementChildren(detectNode);
        if (detectChildren.Count == 0)
            return LenovoPackageState.Update;

        var needed = And(detectChildren.Select(c => EvalNode(c, facts, detectInstall: true)));
        return needed switch
        {
            RuleValue.Yes => LenovoPackageState.Update,
            RuleValue.No => LenovoPackageState.NotApplicable,
            _ => LenovoPackageState.Unknown,
        };
    }

    internal static RuleValue EvalNode(XmlElement node, LenovoMachineFacts facts, bool detectInstall)
    {
        return node.Name switch
        {
            "And" => And(ElementChildren(node).Select(c => EvalNode(c, facts, detectInstall))),
            "Or" => Or(ElementChildren(node).Select(c => EvalNode(c, facts, detectInstall))),
            "Not" => EvalNot(node, facts, detectInstall),
            "_OS" => EvalOs(node, facts),
            "_WindowsBuildVersion" => EvalWindowsBuild(node, facts),
            "_CPUAddressWidth" => EvalCpuWidth(node, facts),
            "_Driver" => EvalDriver(node, facts, detectInstall),
            "_PnPID" => EvalPnPId(node, facts),
            "_Bios" => EvalBios(node, facts, detectInstall),
            "_RegistryKey" => EvalRegistryKey(node, facts),
            "_RegistryKeyValue" => EvalRegistryKeyValue(node, facts, detectInstall),
            "_ExternalDetection" => RuleValue.Unknown,
            _ => RuleValue.Unknown,
        };
    }

    static List<XmlElement> ElementChildren(XmlNode node)
    {
        var list = new List<XmlElement>();
        if (node == null) return list;
        for (int i = 0; i < node.ChildNodes.Count; i++)
            if (node.ChildNodes[i] is XmlElement el) list.Add(el);
        return list;
    }

    static RuleValue EvalNot(XmlElement node, LenovoMachineFacts facts, bool detectInstall)
    {
        var children = ElementChildren(node);
        if (children.Count == 0) return RuleValue.Unknown;
        return Not(And(children.Select(c => EvalNode(c, facts, detectInstall))));
    }

    static RuleValue EvalOs(XmlElement node, LenovoMachineFacts facts)
    {
        var oses = node.SelectNodes("OS")?.OfType<XmlNode>().Select(n => n.InnerText?.Trim() ?? "").Where(s => s.Length > 0).ToArray() ?? [];
        if (oses.Length == 0) return RuleValue.Unknown;
        bool match = oses.Any(os => facts.Os switch
        {
            LenovoOs.Windows11 => os.StartsWith("win11", StringComparison.OrdinalIgnoreCase),
            LenovoOs.Windows10 => os.StartsWith("win10", StringComparison.OrdinalIgnoreCase),
            _ => false,
        });
        return match ? RuleValue.Yes : RuleValue.No;
    }

    static RuleValue EvalWindowsBuild(XmlElement node, LenovoMachineFacts facts)
    {
        string text = node.SelectSingleNode("AddressWidth")?.InnerText ?? node.SelectSingleNode("Version")?.InnerText;
        string digits = KeepVersionChars(text);
        if (digits.Length == 0 || !int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minBuild))
            return RuleValue.Unknown;
        return minBuild <= facts.WindowsBuild ? RuleValue.Yes : RuleValue.No;
    }

    static RuleValue EvalCpuWidth(XmlElement node, LenovoMachineFacts facts)
    {
        string text = node.SelectSingleNode("AddressWidth")?.InnerText;
        if (!int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int width))
            return RuleValue.Unknown;
        return width == facts.CpuAddressWidth ? RuleValue.Yes : RuleValue.No;
    }

    static RuleValue EvalDriver(XmlElement node, LenovoMachineFacts facts, bool detectInstall)
    {
        var hwIds = node.SelectNodes("HardwareID")?.OfType<XmlNode>().Select(n => n.InnerText?.Trim() ?? "").Where(s => s.Length > 0).ToArray() ?? [];
        if (hwIds.Length == 0 || facts.Drivers == null) return RuleValue.Unknown;

        DateTime? ruleDate = DateTime.TryParse(node.SelectSingleNode("Date")?.InnerText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        Version ruleVer = Version.TryParse(KeepVersionChars(node.SelectSingleNode("Version")?.InnerText), out var v) ? v : null;

        var driver = facts.Drivers.FirstOrDefault(di => hwIds.Any(id =>
            di.DeviceId.StartsWith(id, StringComparison.OrdinalIgnoreCase)
            || di.HardwareId.StartsWith(id, StringComparison.OrdinalIgnoreCase)));

        if (driver == null) return RuleValue.No;

        bool newerAvailable = false;
        if (ruleDate.HasValue && driver.Date.HasValue && ruleVer != null && driver.Version != null)
            newerAvailable = ruleDate.Value >= driver.Date.Value && ruleVer > driver.Version;
        else if (ruleVer != null && driver.Version != null)
            newerAvailable = ruleVer > driver.Version;
        else if (ruleVer != null || detectInstall)
            return RuleValue.Unknown; // there is a driver, but nothing to compare it by

        bool result = detectInstall ? newerAvailable : !newerAvailable;
        return result ? RuleValue.Yes : RuleValue.No;
    }

    static RuleValue EvalPnPId(XmlElement node, LenovoMachineFacts facts)
    {
        string hwId = node.InnerText?.Trim();
        if (string.IsNullOrEmpty(hwId) || facts.Drivers == null) return RuleValue.Unknown;
        bool exists = facts.Drivers.Any(di =>
            di.DeviceId.StartsWith(hwId, StringComparison.OrdinalIgnoreCase)
            || di.HardwareId.StartsWith(hwId, StringComparison.OrdinalIgnoreCase));
        return exists ? RuleValue.Yes : RuleValue.No;
    }

    static RuleValue EvalBios(XmlElement node, LenovoMachineFacts facts, bool detectInstall)
    {
        var levels = node.SelectNodes("Level")?.OfType<XmlNode>().Select(n => n.InnerText?.Trim() ?? "").Where(s => s.Length > 0).ToArray() ?? [];
        if (levels.Length == 0 || string.IsNullOrEmpty(facts.BiosPrefix) || !facts.BiosVersion.HasValue)
            return RuleValue.Unknown;

        var parsed = new List<(string Prefix, int Version)>();
        foreach (string lvl in levels)
        {
            var (p, v) = LenovoMachineFacts.ParseBios(lvl);
            if (p == null || !v.HasValue) return RuleValue.Unknown;
            parsed.Add((p, v.Value));
        }

        bool match = detectInstall
            ? parsed.All(l => l.Prefix == facts.BiosPrefix && l.Version > facts.BiosVersion.Value)
            : parsed.Any(l => l.Prefix == facts.BiosPrefix && l.Version == facts.BiosVersion.Value);
        return match ? RuleValue.Yes : RuleValue.No;
    }

    static RuleValue EvalRegistryKey(XmlElement node, LenovoMachineFacts facts)
    {
        string key = node.SelectSingleNode("Key")?.InnerText?.Trim();
        if (string.IsNullOrEmpty(key) || facts.RegistryKeyExists == null) return RuleValue.Unknown;
        return facts.RegistryKeyExists(key) ? RuleValue.Yes : RuleValue.No;
    }

    static RuleValue EvalRegistryKeyValue(XmlElement node, LenovoMachineFacts facts, bool detectInstall)
    {
        string key = node.SelectSingleNode("Key")?.InnerText?.Trim();
        string keyName = node.SelectSingleNode("KeyName")?.InnerText?.Trim();
        string verText = node.SelectSingleNode("Version")?.InnerText;
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(keyName) || !Version.TryParse(KeepVersionChars(verText), out var ruleVer))
            return RuleValue.Unknown;
        if (facts.RegistryGetValue == null) return RuleValue.Unknown;

        var (exists, val) = facts.RegistryGetValue(key, keyName);
        if (!exists)
            return detectInstall ? RuleValue.No : RuleValue.Yes;

        string installedText = val ?? "";
        if (detectInstall && installedText.Any(char.IsWhiteSpace))
            installedText = installedText.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? installedText;

        if (!Version.TryParse(installedText, out var installedVer))
            return RuleValue.Unknown;

        bool match = detectInstall ? ruleVer > installedVer : ruleVer <= installedVer;
        return match ? RuleValue.Yes : RuleValue.No;
    }

    static string KeepVersionChars(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var chars = s.Where(c => char.IsDigit(c) || c == '.').ToArray();
        return new string(chars);
    }
}
