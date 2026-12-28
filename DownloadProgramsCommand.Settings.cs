using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileExplorer;

// The Downloads settings for another program (docs/DOWNLOADS-PARITY.md, PROG-22): what the page shows, and its changes through the same rules
// (DownloadsRules). Reading needs no right; what the owner alone sees there are the allowed programs.
internal sealed partial class DownloadProgramsCommand
{
    static readonly string[] Secrets = ["torbox_key", "proxy_password", "sign_ins"];
    static readonly string[] Actions = ["start", "restart", "update_hosts", "check_torbox", "torbox_sites", "check_sign_ins"];

    async Task<JsonObject> SettingsAsync(Request ask, AllowedProgram allowed)
    {
        // Also for changes that change nothing: the list of programs is the owner's to show either way.
        Task<JsonObject> ReadAsync() => !ask.Programs || allowed?.Rights.All == true ? SettingsNowAsync(ask)
            : AskedAsync(ask, allowed, "settings\n" + ask.Program, "see which programs may download", "The list of allowed programs is yours.", ["Shows it their names, folders and rights, this once; no keys"], [], null, () => SettingsNowAsync(ask));
        if (!ask.Changes) return await ReadAsync();

        var plan = await PlanSettingsAsync(ask);
        if (plan.Rows.Count == 0) return (await ReadAsync()).Also("changed", new JsonArray());
        bool account = ask.Do.Any(d => d is "check_torbox" or "torbox_sites"), others = plan.Changes || ask.Do.Any(d => d is "start" or "restart" or "update_hosts" or "check_sign_ins");
        // The programs' list is read only (PROG-23), but it is shown to one with the third right only.
        bool all = allowed?.Rights.All == true;
        if (allowed != null && !plan.TurnsOn && (all || !others && !ask.Programs) && (!account || allowed.Rights.TorBox)) return await ChangeSettingsAsync(ask);
        string why = string.Join(" ", new[]
        {
            plan.TurnsOn ? "Downloads is off, and turning it on is asked each time." : null, others && !all ? "The settings are yours." : null, account && allowed?.Rights.TorBox != true ? TorBoxWhy : null,
            ask.Programs && !all ? "It also wants to see the list of allowed programs." : null,
        }.OfType<string>());
        return await AskedAsync(ask, allowed, "settings\n" + ask.Program, "change the Downloads settings", why, [], plan.Rows, async () => (await PlanSettingsAsync(ask)).Rows, () => ChangeSettingsAsync(ask));
    }

    // --- reading ---

    async Task<JsonObject> SettingsNowAsync(Request ask)
    {
        var gaps = new Gaps();
        var s = client.ReadSettings();
        bool on = client.Enabled, runs = on && await client.IsAliveAsync();
        var state = runs ? await gaps.TryAsync("state", () => client.StateAsync()) : null;
        string[] waits = state?.Restart ?? [];
        var ours = waits.Select(w => DownloadsRules.OwnedOptions.GetValueOrDefault(w, w)).ToHashSet();
        var settings = new JsonObject { ["enabled"] = new JsonObject { ["value"] = on, ["default"] = false, ["changed"] = on, ["kind"] = "bool" } };
        foreach (var setting in DownloadsRules.All)
        {
            JsonNode value = setting.Read(s), standard = DownloadsRules.Default(setting);
            settings[setting.Id] = new JsonObject
            {
                ["value"] = Open(setting, value), ["default"] = Open(setting, standard), ["changed"] = !JsonNode.DeepEquals(value, standard), ["kind"] = setting.Kind,
                ["values"] = setting.Values == null ? null : Array(setting.Values), ["min"] = setting.Min, ["max"] = setting.Max, ["after_restart"] = ours.Contains(setting.Id),
            };
        }
        var o = new JsonObject
        {
            ["enabled"] = on, ["service"] = !on ? "off" : runs ? "running" : "stopped", ["engine_version"] = runs ? client.ReadRpcInfo()?.Engine : null, ["settings"] = settings,
            ["folders"] = new JsonObject { ["hosts"] = Path.Combine(client.DownloadsDir, "hosts"), ["agent"] = DownloadsAgent.EffectiveDir(s) },
            ["secrets"] = new JsonObject
            {
                ["torbox_key"] = TorBoxKey.Saved, ["proxy_password"] = DownloadsSecrets.Saved(DownloadsSecrets.ProxyTarget),
                ["sign_ins"] = new JsonArray([.. DownloadSignIns.List(client).Select(i =>
                {
                    string trouble = state?.Accounts?.GetValueOrDefault(i.Host);
                    return new JsonObject { ["host"] = i.Host, ["user"] = i.User, ["needs_attention"] = state == null ? null : trouble != null, ["reason"] = trouble == null ? null : Public(trouble) };
                })]),
            },
            ["restart_needed"] = Array(waits), ["schedule"] = Schedule(state),
            ["refused"] = new JsonArray([.. (state?.Refused ?? []).Select(r => new JsonObject { ["name"] = r.Key, ["message"] = Public(r.Value) })]),
        };
        if (runs)
        {
            if (await gaps.TryAsync("engine", () => client.EngineOptionsAsync()) is { } options) (o["engine"], o["engine_choices"]) = (EngineNow(s, options, waits), ChoicesNow(s, options));
            if (s.ClickNLoad.Enabled)
            {
                await gaps.TryAsync("clicknload", async () => await client.ListAllPagedAsync(allowRestart: false) is { Complete: true } list ? list : null);
                o.Also("clicknload_problem", client.ClickNLoadProblem);
            }
        }
        else if (on) gaps.Names.Add("engine");
        if (ask.Programs)
            o["programs"] = new JsonArray([.. programs.List().Select(p => new JsonObject
            {
                ["name"] = p.Name, ["program"] = p.Exe, ["folders"] = Array(p.Folders ?? []), ["allowed_since"] = p.Allowed.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["rights"] = new JsonObject { ["torbox"] = p.Rights.TorBox, ["upload"] = p.Rights.Upload, ["all"] = p.Rights.All },
            })]);
        return gaps.Into(o.Also("notice", client.DamagedSettingsNotice));
    }

    /// Contract 8: an address that was typed with a sign-in or a key in it.
    static JsonNode Open(DownloadSetting setting, JsonNode value) => setting.Kind == "text" ? Public((string)value) : value;

    static string EngineValue(DownloadsSettings s, EngineOption o) => s.Engine.TryGetValue(o.Name, out string v) ? v : o.Default;

    static JsonNode Open(EngineOption o, string value) => o.Name is "bt-tracker" or "bt-exclude-tracker"
        ? string.Join(",", (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t == "*" ? t : DownloadsRules.WithoutPasskey(t))) : Public(value);

    /// The options that have a setting of Pathweft's own are left out: that is the one to change.
    static JsonObject EngineNow(DownloadsSettings s, EngineOption[] options, string[] waits)
    {
        var all = new JsonObject();
        foreach (var o in options.Where(o => !DownloadsRules.OwnedOptions.ContainsKey(o.Name)))
        {
            var row = new JsonObject
            {
                ["type"] = o.Type, ["group"] = o.Group, ["description"] = o.Description, ["values"] = o.Values.Length == 0 ? null : Array(o.Values), ["min"] = o.Min, ["max"] = o.Max,
                ["live"] = o.Live, ["changed"] = s.Engine.ContainsKey(o.Name), ["after_restart"] = waits.Contains(o.Name),
            };
            if (DownloadsRules.SecretOptions.Contains(o.Name)) row["set"] = !string.IsNullOrEmpty(EngineValue(s, o));
            else (row["value"], row["default"]) = (Open(o, EngineValue(s, o)), Open(o, o.Default));
            all[o.Name] = row;
        }
        return all;
    }

    static JsonObject ChoicesNow(DownloadsSettings s, EngineOption[] options)
    {
        var byName = options.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var all = new JsonObject();
        foreach (var c in DownloadsRules.EngineChoices)
        {
            string now = c.Read(n => byName.TryGetValue(n, out var o) ? EngineValue(s, o) : null), standard = c.Read(n => byName.GetValueOrDefault(n)?.Default);
            all[c.Id] = new JsonObject { ["value"] = now, ["default"] = standard, ["changed"] = now != standard, ["values"] = Array(c.Choices.Select(x => x.Value)) };
        }
        return all;
    }

    // --- changing ---

    sealed class SettingsPlan
    {
        internal readonly List<string> Rows = [], Ids = [];
        internal readonly List<Action<DownloadsSettings>> Writes = [];
        internal bool? Enable;
        internal bool TurnsOn, Changes;
    }

    /// All of it is checked before anything is asked or written; `old → new` is what the owner sees.
    async Task<SettingsPlan> PlanSettingsAsync(Request ask)
    {
        var plan = new SettingsPlan();
        var wrong = new List<string>();
        var set = ask.Set is { } given ? given.EnumerateObject().ToDictionary(p => p.Name, p => p.Value) : [];
        DownloadsSettings before = client.ReadSettings(), after = client.ReadSettings();
        if (set.Remove("enabled", out var on) || ask.Reset.Contains("enabled"))
        {
            if (on.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Undefined)) wrong.Add("enabled: must be true or false");
            else if ((plan.Enable = on.ValueKind == JsonValueKind.True) != client.Enabled)
            {
                plan.TurnsOn = plan.Enable == true;
                plan.Rows.Add("Downloads: " + (plan.TurnsOn ? "off → on; its service starts now and with Windows" : "on → off; its service stops, and all downloads with it"));
                plan.Ids.Add("enabled");
            }
            else plan.Enable = null;
        }
        // In the order of the table: a folder that follows another one comes after it.
        foreach (var setting in DownloadsRules.All)
        {
            if (!set.Remove(setting.Id, out var value))
            {
                if (!ask.Reset.Contains(setting.Id)) continue;
                using var standard = JsonDocument.Parse(DownloadsRules.Default(setting)?.ToJsonString() ?? "null");
                value = standard.RootElement.Clone();
            }
            try { setting.Write(after, value); plan.Writes.Add(s => setting.Write(s, value)); }
            catch (ArgumentException ex) { wrong.Add($"{setting.Id}: {ex.Message}"); }
        }
        after.Normalize();
        foreach (var setting in DownloadsRules.All)
        {
            JsonNode old = setting.Read(before), now = setting.Read(after);
            if (JsonNode.DeepEquals(old, now)) continue;
            plan.Rows.Add($"{setting.Id}: {Said(old)} → {Said(now)}");
            plan.Ids.Add(setting.Id);
        }
        await PlanEngineAsync(ask, set, before, plan, wrong);
        PlanSecrets(ask, plan);
        plan.Changes = plan.Rows.Count > 0;
        if (ask.Do.Contains("start") || ask.Do.Contains("restart"))
            if (!client.Enabled && !plan.TurnsOn || plan.Enable == false) wrong.Add("do: Downloads is off; set enabled to true");
        plan.Rows.AddRange(ask.Do.Select(d => d switch
        {
            "start" => "Starts the downloads service", "restart" => "Restarts the downloads service; running downloads stop for a moment", "update_hosts" => "Looks for newer host files",
            "check_torbox" => "Checks your TorBox account", "check_sign_ins" => "Asks Mega what your account there is and has left", _ => "Reads which sites your TorBox account fetches from, and what is left of today's share",
        }));
        return wrong.Count == 0 ? plan : throw new Refusal(Refused, "refused", "bad_option", string.Join(" ", wrong));
    }

    static string Said(JsonNode value) => value is JsonArray { Count: 0 } || value is JsonValue v && v.TryGetValue(out string text) && text.Length == 0 ? "(empty)" : value is JsonValue plain ? plain.ToString() : value?.ToJsonString() ?? "(empty)";

    async Task PlanEngineAsync(Request ask, Dictionary<string, JsonElement> set, DownloadsSettings before, SettingsPlan plan, List<string> wrong)
    {
        string[] reset = [.. ask.Reset.Where(r => r != "enabled" && DownloadsRules.All.All(s => s.Id != r))];
        if (set.Count == 0 && reset.Length == 0) return;
        if (!client.Enabled) { wrong.Add($"{string.Join(", ", set.Keys.Concat(reset))}: not a setting of Pathweft's own; for the engine's options turn Downloads on first."); return; }
        var options = (await client.EngineOptionsAsync()).ToDictionary(o => o.Name, StringComparer.Ordinal);
        string Standard(string name) => options.GetValueOrDefault(name)?.Default ?? "";
        var asked = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string id in set.Keys.Concat(reset))
        {
            bool given = set.TryGetValue(id, out var value);
            if (DownloadsRules.EngineChoices.FirstOrDefault(c => c.Id == id) is { } choice)
            {
                try { foreach (var (name, v) in given ? choice.For(DownloadsRules.OneOf(value.ValueKind == JsonValueKind.String ? value.GetString() : null, [.. choice.Choices.Select(c => c.Value)])) : choice.Options.ToDictionary(n => n, Standard)) asked[name] = v; }
                catch (ArgumentException ex) { wrong.Add($"{id}: {ex.Message}"); }
            }
            else if (DownloadsRules.OwnedOptions.TryGetValue(id, out string ours)) wrong.Add($"{id}: use {ours}");
            else if (!options.TryGetValue(id, out var option)) wrong.Add($"{id}: there is no such setting");
            else if (!given) asked[id] = option.Default;
            else if (EngineText(value) is not { } text) wrong.Add($"{id}: must be a text, a number, true, false or a list of texts");
            else asked[id] = text;
        }
        if (wrong.Count > 0) return;
        var (changes, errors) = await DownloadsRules.CheckEngineAsync(client, asked, Standard);
        wrong.AddRange(errors.Select(e => $"{e.Key}: {e.Value}"));
        if (changes.Count == 0) return;
        foreach (var (name, value) in changes)
        {
            bool secret = DownloadsRules.SecretOptions.Contains(name);
            string Shown(string v) => string.IsNullOrEmpty(v) ? "(empty)" : secret ? "(set)" : v.Replace("\n", ", ");
            plan.Rows.Add($"{name}: {Shown(before.Engine.GetValueOrDefault(name) ?? Standard(name))} → {Shown(value)}{(options.GetValueOrDefault(name)?.Live == false ? "; takes effect after a restart" : "")}");
            plan.Ids.Add(name);
        }
        plan.Writes.Add(s => DownloadsRules.WriteEngine(s, changes, Standard));
    }

    static string EngineText(JsonElement v)
    {
        string text = v.ValueKind switch
        {
            JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Number => v.GetRawText(), JsonValueKind.String => v.GetString(),
            JsonValueKind.Array when v.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String) => string.Join(",", v.EnumerateArray().Select(i => i.GetString())), _ => null,
        };
        return text is { Length: <= 65536 } && !text.Any(char.IsControl) ? text : null;
    }

    static void PlanSecrets(Request ask, SettingsPlan plan)
    {
        if (ask.HasTorBoxKey) plan.Rows.Add(ask.TorBoxKey == null ? "Removes the TorBox key" : "Saves another TorBox key");
        if (ask.HasProxyPassword) plan.Rows.Add(ask.ProxyPassword == null ? "Removes the password of the proxy" : "Saves another password for the proxy");
        plan.Rows.AddRange(ask.SignIns.Select(i => i.Password == null ? "Removes the sign-in for " + i.Host : $"Saves a sign-in for {i.Host}, as {i.User}"));
    }

    /// Worked out once more, so that what was changed meanwhile stays; then in the order of the page: the settings, the service, its actions.
    async Task<JsonObject> ChangeSettingsAsync(Request ask)
    {
        var plan = await PlanSettingsAsync(ask);
        var errors = new JsonArray();
        var did = new JsonObject();
        void Fail(string name, string message) => errors.Add(new JsonObject { ["name"] = name, ["message"] = Public(message) });
        if (plan.Writes.Count > 0)
            try { client.UpdateSettings(s => { foreach (var write in plan.Writes) write(s); }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new Refusal(Refused, "refused", "not_saved", "The settings were not saved: " + ex.Message); }
        Keep("secrets.torbox_key", ask.HasTorBoxKey, () => { if (ask.TorBoxKey == null) TorBoxKey.Remove(); else TorBoxKey.Save(ask.TorBoxKey); });
        Keep("secrets.proxy_password", ask.HasProxyPassword, () =>
        {
            if (ask.ProxyPassword == null) DownloadsSecrets.Remove(DownloadsSecrets.ProxyTarget);
            else DownloadsSecrets.Save(DownloadsSecrets.ProxyTarget, client.ReadSettings().Proxy.User, ask.ProxyPassword);
        });
        foreach (var i in ask.SignIns) Keep("secrets.sign_ins " + i.Host, true, () => { if (i.Password == null) DownloadSignIns.Remove(i.Host, client); else DownloadSignIns.Save(i.Host, i.User, i.Password, client); });
        if (plan.Enable is { } on && !await client.SetEnabledAsync(on)) Fail("enabled", client.LastError ?? (on ? "The downloads service did not start." : "The downloads service did not stop."));
        // MEGA-R1: whether it works is said at once; a code is the owner's to type, in Settings.
        if (plan.Ids.Contains("secrets.sign_ins " + DownloadSignIns.Mega) && ask.SignIns.Any(i => i.Host == DownloadSignIns.Mega && i.Password != null) && client.Enabled && !ask.Do.Contains("check_sign_ins"))
            try { await DownloadSignIns.Ending; await client.CheckSiteAsync(DownloadSignIns.Mega); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { Fail("secrets.sign_ins " + DownloadSignIns.Mega, ex.Message); }
        foreach (string action in Actions.Where(ask.Do.Contains))
            try { did[action] = await DoAsync(action); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { did[action] = new JsonObject { ["ok"] = false, ["message"] = Public(ex.Message) }; Fail(action, ex.Message); }
        var o = await SettingsNowAsync(ask);
        (o["changed"], o["errors"]) = (Array(plan.Ids), errors);
        if (did.Count > 0) o["did"] = did;
        return o;

        void Keep(string name, bool asked, Action save)
        {
            if (!asked) return;
            try { save(); plan.Ids.Add(name); }
            catch (Exception ex) when (ex is Win32Exception or ArgumentException or IOException or UnauthorizedAccessException) { Fail(name, ex is Win32Exception ? "Credential Manager refused it: " + ex.Message : ex.Message); }
        }
        async Task<JsonObject> DoAsync(string action)
        {
            switch (action)
            {
                case "start": return await client.StartAsync() ? Fine() : throw new IOException(client.LastError ?? "The downloads service did not start.");
                case "restart": return await client.RestartAsync() ? Fine() : throw new IOException(client.LastError ?? "The downloads service did not restart.");
                case "update_hosts": return Fine().Also("updated", await client.UpdateHostsAsync());
                case "check_torbox":
                    var (ok, message) = await client.CheckTorBoxAsync();
                    return new JsonObject { ["ok"] = ok, ["message"] = message };
                case "check_sign_ins":
                    var accounts = new JsonArray();
                    // The only site whose account can be asked.
                    if (DownloadSignIns.List(client).Any(s => s.Host == DownloadSignIns.Mega))
                    {
                        await DownloadSignIns.Ending;
                        accounts.Add(Account(DownloadSignIns.Mega, await client.CheckSiteAsync(DownloadSignIns.Mega)));
                    }
                    return Fine().Also("accounts", accounts);
                default:
                    return Fine().Also("sites", new JsonArray([.. (await client.TorBoxSitesAsync()).Select(s => new JsonObject
                    {
                        ["name"] = s.Name, ["domains"] = s.Domains, ["works"] = s.Up, ["video_or_music"] = s.Stream, ["note"] = s.Note,
                        ["links_used"] = s.LinksUsed, ["links_limit"] = s.LinksLimit > 0 ? s.LinksLimit : null, ["bytes_used"] = s.BytesUsed, ["bytes_limit"] = s.BytesLimit > 0 ? s.BytesLimit : null,
                    })]));
            }
            static JsonObject Fine() => new() { ["ok"] = true };
            static JsonObject Account(string host, SiteAccount a) => new()
            {
                ["host"] = host, ["works"] = a.Ok && a.Message == null, ["message"] = a.Message == null ? null : Public(a.Message), ["kind"] = a.Kind, ["paid"] = a.Ok ? a.Paid : null,
                ["until"] = a.Until?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["ended"] = a.Ok ? a.Expired : null, ["cycle"] = a.Cycle,
                ["traffic"] = a.Traffic is not { } t ? null : new JsonObject { ["most"] = t.Most, ["left"] = t.Left, ["used"] = t.Used, ["reserved"] = t.Reserved, ["usable"] = t.Usable },
                ["shared"] = a.Shared is not { } s ? null : new JsonObject { ["percent"] = s.Percent, ["reserved"] = s.Reserved },
            };
        }
    }

    sealed partial class Request
    {
        internal JsonElement? Set;
        internal string[] Reset = [], Do = [];
        internal bool Programs, HasTorBoxKey, HasProxyPassword;
        internal string TorBoxKey, ProxyPassword;
        /// Without a password: the one that is saved goes.
        internal (string Host, string User, string Password)[] SignIns = [];
        internal bool Changes => Set != null || Reset.Length > 0 || Do.Length > 0 || HasTorBoxKey || HasProxyPassword || SignIns.Length > 0;

        void ReadSettings(JsonElement e)
        {
            Programs = Flag(e, "programs");
            string[] Names(string name) => [.. Items(e, name, 1000, JsonValueKind.String).Select(i => i.GetString()).Distinct()];
            (Reset, Do) = (Names("reset"), Names("do"));
            if (Do.Except(Actions).Any()) throw new BadRequestException("do must be some of: " + string.Join(", ", Actions) + ".");
            if (e.TryGetProperty("set", out var set))
            {
                if (set.ValueKind != JsonValueKind.Object) throw new BadRequestException("set must be an object.");
                string[] names = [.. set.EnumerateObject().Select(p => p.Name)];
                if (names.Distinct().Count() != names.Length || names.Intersect(Reset).Any()) throw new BadRequestException("set and reset name a setting twice.");
                if (names.Length > 0) Set = set.Clone(); // the request's document ends before this is used
            }
            if (!e.TryGetProperty("secrets", out var secrets)) return;
            if (secrets.ValueKind != JsonValueKind.Object) throw new BadRequestException("secrets must be an object.");
            Only(secrets, Secrets, "secrets.");
            (HasTorBoxKey, TorBoxKey) = Secret(secrets, "torbox_key");
            (HasProxyPassword, ProxyPassword) = Secret(secrets, "proxy_password");
            SignIns = [.. Items(secrets, "sign_ins", 1000, JsonValueKind.Object).Select(i =>
            {
                Only(i, ["host", "user", "password"], "secrets.sign_ins.");
                string host = DownloadSignIns.NormalizeHost(Text(i, "host", 253)), user = Text(i, "user", 256)?.Trim();
                var (given, password) = Secret(i, "password");
                if (host.Length == 0 || !given || password != null && string.IsNullOrEmpty(user)) throw new BadRequestException("secrets.sign_ins needs host, user and password; a password of null removes it.");
                return (host, user, password);
            })];
        }

        /// null takes it away; an empty text is a mistake.
        static (bool Given, string Value) Secret(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? (false, null) : v.ValueKind == JsonValueKind.Null ? (true, null)
            : Text(e, name, 1024) is { } s && s.Trim().Length > 0 && !s.Any(char.IsControl) ? (true, s) : throw new BadRequestException(name + " must be a text, or null to remove it.");
    }
}
