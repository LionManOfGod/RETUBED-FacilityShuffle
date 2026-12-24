using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using Footlong;
using Footlong.AI;
using Footlong.Content;
using Footlong.ProcGen;
using Footlong.PCG;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using ConfigPage = Footlong.VendOS.ConfiguR.ConfiguR;

// Lab only. Loads every level at several sizes and enemy settings, then quits.
[BepInPlugin("local.retubed.shuffleprobe", "Shuffle Probe", "1.0.0")]
[BepInDependency("local.retubed.facilityshuffle")]
public sealed class Probe : BaseUnityPlugin
{
    int next, errors;
    float at;
    string[] cases;
    bool loading;
    ConfigFile settings;

    void Awake()
    {
        // Each case is "seed,stage,size,enemies" and optionally the options to turn off.
        cases = Environment.GetEnvironmentVariable("SHUFFLE_PROBE").Split(';');
        settings = BepInEx.Bootstrap.Chainloader.PluginInfos["local.retubed.facilityshuffle"].Instance.Config;
        Application.logMessageReceived += (text, stack, type) => {
            if (loading && (type == LogType.Exception || type == LogType.Error)) errors++;
        };
    }

    void Update()
    {
        try { Tick(); }
        catch (Exception ex) { Logger.LogError(ex); Application.Quit(1); enabled = false; }
    }

    void Tick()
    {
        float now = Time.realtimeSinceStartup;
        if (!loading)
        {
            var hub = UnityEngine.Object.FindFirstObjectByType<HubManager>();
            if (!hub && next == 0) return;
            if (at == 0) at = now + 6;
            if (now < at) return;
            if (next == 0 && Environment.GetEnvironmentVariable("SHUFFLE_DUMP") == "1") Dump();
            if (next == cases.Length) { Logger.LogInfo("PROBE done"); Application.Quit(0); enabled = false; return; }
            if (next == 0 && Environment.GetEnvironmentVariable("SHUFFLE_PAGE") == "1" && !CheckPage(now)) return;
            Load(cases[next].Split(',').Select(int.Parse).ToArray());
            loading = true; errors = 0; at = now + 60;
            return;
        }
        var facility = UnityEngine.Object.FindFirstObjectByType<Facility>();
        if (now > at) throw new TimeoutException($"Level did not finish: {cases[next]} state={(facility ? facility.State.ToString() : "none")} generated={facility && facility.levelGen.DoneGenerating} settle={settle}");
        if (!facility || facility == last || facility.State != Facility.GameState.Playing || !facility.levelGen.DoneGenerating) return;
        if (settle == 0)
        {
            // Doors and locks cut the walkable mesh. Clear them so the check
            // shows whether the rooms really connect.
            foreach (var door in UnityEngine.Object.FindObjectsByType<NavMeshObstacle>(FindObjectsSortMode.None)) door.enabled = false;
            settle = now + .7f;
            return;
        }
        if (now < settle) return;
        settle = 0;
        last = facility;
        Report(facility, now);
        loading = false; next++; at = now + .1f;
    }
    float settle, started;
    int off;
    static readonly string[] options = { "Shuffle map order", "Difficulty follows progress", "Tiered loot", "Gun rooms",
        "Only new blueprints", "Keep taking blueprints", "Blueprint alarm" };

    static object Mod(string field) => AccessTools.Field(BepInEx.Bootstrap.Chainloader.PluginInfos["local.retubed.facilityshuffle"].Instance.GetType(), field).GetValue(null);

    static void Expect(bool good, string what) { if (!good) throw new InvalidOperationException("Option check failed: " + what); }

    // Compares what each option is meant to change with the level that was built.
    void CheckOptions(System.Collections.Generic.List<RoomPlan> rooms)
    {
        var layouts = (Type[])Mod("layouts");
        var order = Facility.Run.bakedCampaign[0].levels.Select(l => Array.IndexOf(layouts, l.GetLevel().layout.GetType())).ToArray();
        int stage = Facility.Run.currentStage.stage;
        bool native = order.SequenceEqual(Enumerable.Range(0, 6)), moved = order[stage] != stage;
        Expect(native == ((off & 1) != 0), "map order " + string.Join(",", order));
        Expect((Mod("active") != null) == (moved && (off & 2) == 0), "difficulty");
        if (stage < 5) Expect((Mod("equipment") != null) == ((off & 4) == 0), "tiered loot");
        int gunRooms = rooms.Count(r => r.profile.name.Contains("SecOffice") || r.profile.name.Contains("Microrange") || r.profile.name.Contains("Gunsmith"));
        if ((off & 8) == 0) Expect(gunRooms > 0, "no gun room"); else Expect(Mod("standaloneRooms") == null, "gun room stock");

        var machines = UnityEngine.Object.FindObjectsByType<Vendo>(FindObjectsSortMode.None).Where(m => m.AttachedCHIPs.Any(c => c)).ToArray();
        var known = (System.Collections.Generic.HashSet<string>)AccessTools.Method(BepInEx.Bootstrap.Chainloader.PluginInfos["local.retubed.facilityshuffle"].Instance.GetType(), "KnownBlueprints").Invoke(null, null);
        var offered = machines.SelectMany(m => m.AttachedCHIPs).Where(c => c).SelectMany(c => c.StoredItems).ToArray();
        int owned = offered.Count(i => known.Contains(i.RefId.RefId));
        if ((off & 16) == 0) Expect(owned == 0, "offered an owned blueprint");
        else if ((off & 256) != 0 && machines.Length > 0) Expect(owned == offered.Length && owned > 0, "original stock");
        string taken = "none";
        var security = Singleton<SecuritySystem>.I;
        if (machines.Length > 0 && security)
        {
            var machine = machines[0];
            var sockets = (CHIPSocket[])AccessTools.Field(typeof(Vendo), "_chipSockets").GetValue(machine);
            var update = AccessTools.Method(typeof(Vendo), "UpdateChips");
            var last = AccessTools.Field(typeof(SecuritySystem), "lastAlertStartTime");
            bool[] rang = new bool[2];
            for (int i = 0; i < 2; ++i)
            {
                if (SecuritySystem.AlertActive) security.CancelAlert();
                last.SetValue(security, -100f);
                // The event the socket sends when a chip comes out.
                update.Invoke(machine, new object[] { true });
                rang[i] = SecuritySystem.AlertActive;
            }
            if (SecuritySystem.AlertActive) security.CancelAlert();
            bool locked = sockets.All(s => s.SocketLocked), open = sockets.All(s => !s.SocketLocked);
            Expect((off & 32) != 0 ? locked : open, "machine lock");
            Expect(rang[0] == ((off & 64) == 0), "alarm on first chip");
            if ((off & 32) == 0) Expect(!rang[1], "second alarm");
            taken = (locked ? "locked" : "open") + (rang[0] ? "+alarm" : "+silent");
        }
        Logger.LogInfo($"PROBE options off={off} order={string.Join("", order)} gunrooms={gunRooms} machines={machines.Length} offered={offered.Length} owned={owned} take={taken}");
    }
    Facility last;

    void Load(int[] v)
    {
        // Up to 400 is the internal scale used for calibration. Anything larger
        // is 1000 plus the slider's own percentage.
        var shared = BepInEx.Bootstrap.Chainloader.PluginInfos["local.retubed.facilityshuffle"].Instance.GetType().Assembly
            .GetType("StageSize").GetField("Shared", BindingFlags.Static | BindingFlags.NonPublic);
        bool scale = v[2] <= 400;
        shared.SetValue(null, scale ? (Func<int>)(() => v[2]) : null);
        if (!scale && v[1] < 5) settings[new ConfigDefinition("Level size", $"Level {v[1] + 1} percent")].BoxedValue = v[2] - 1000;
        string npc = Environment.GetEnvironmentVariable("SHUFFLE_NPCS");
        if (npc != null) foreach (var pair in npc.Split(',')) settings[new ConfigDefinition("NPC spawn chance", pair.Split('=')[0])].BoxedValue = int.Parse(pair.Split('=')[1]);
        settings[new ConfigDefinition("Enemies", $"Level {v[1] + 1} percent")].BoxedValue = v[3];
        off = v.Length > 4 ? v[4] : 0;
        for (int i = 0; i < options.Length; ++i) settings[new ConfigDefinition("Options", options[i])].BoxedValue = (off & 1 << i) == 0;
        const string p = "extref://footlong.base/";
        var mode = ContentLoadManager.GetAssetsOfType<FacilityGameMode>().Single(x => x.RefId.ToString() == p + "FacilityGameMode/FGM_Campaign");
        var campaign = ContentLoadManager.GetAssetsOfType<FacilityCampaign>().Single(x => x.RefId.ToString() == p + "FCampaign_Main");
        var scene = ContentLoadManager.GetAssetsOfType<SceneDef>().Single(x => x.RefId.ToString() == p + "SceneDef_Facility");
        var config = new FacilityRun.Config { mode = mode.RefId, campaign = campaign.RefId, isMultiLevelRun = true,
            seed = v[0], randomizeSeed = false, disableRepopulation = true };
        config.loadout = mode.GetLoadouts().Select(x => x.GetAsset()).First(x => x && !x.paid && x.IsUnlocked()).RefId;
        Facility.StartRun(config);
        Facility.Run.currentStage = new FacilityRun.StagePointer(0, v[1]);
        if ((off & 256) != 0)
        {
            // This disposable profile now owns every blueprint.
            SaveManager.CurrentProfile.TryGetComponent<Footlong.VendOS.VendOS.VendOsSaveData>("footlong.base", "VendOS", out var save);
            if (save == null) throw new InvalidOperationException("No blueprint record in this profile.");
            foreach (var item in ItemDb.GetAllItems()) save.UploadedItems.Add(item.RefId);
        }
        started = Time.realtimeSinceStartup;
        FLSceneManager.SceneTransitionAsync(scene, false, false);
    }

    void Report(Facility facility, float now)
    {
        var level = facility.levelGen.level;
        var rooms = level.layout.rooms;
        var creator = Facility.Run.GetCurrentLevel().GetLevel().layout;
        // Follow the walkable mesh from the player to every room. Locked doors
        // can block it at any size, so compare with the same seed at 100.
        var player = Singleton<Player>.I ? Singleton<Player>.I.transform.position : Camera.main.transform.position;
        int reached = 0;
        float walk = 0;
        var path = new NavMeshPath();
        if (NavMesh.SamplePosition(player, out var a, 12, NavMesh.AllAreas))
            foreach (var room in rooms)
                if (room.instance && NavMesh.SamplePosition(room.instance.transform.position, out var b, 8, NavMesh.AllAreas) &&
                    NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete)
                {
                    reached++;
                    if (room.profile.name.Contains("Trainstation"))
                        for (int i = 1; i < path.corners.Length; ++i) walk += Vector3.Distance(path.corners[i - 1], path.corners[i]);
                }
        // A room's origin can sit off the mesh, so try points across the room.
        bool Near(RoomPlan room)
        {
            for (int dx = -2; dx <= 2; ++dx) for (int dz = -2; dz <= 2; ++dz) for (int dy = -1; dy <= 1; ++dy)
                if (NavMesh.SamplePosition(room.instance.transform.position + new Vector3(dx * 4, dy * 3, dz * 4), out var b, 2, NavMesh.AllAreas) &&
                    NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete) return true;
            return false;
        }
        var lost = rooms.Where(room => room.instance && !Near(room)).ToArray();
        string cut = lost.Length + ":" + string.Join(",", lost.Take(6).Select(room => room.profile.name.Replace("Room_Bunker_", "")));
        if (Environment.GetEnvironmentVariable("SHUFFLE_PITS") == "1")
            Logger.LogInfo("PROBE pits " + string.Join(" ", rooms.Where(r => r.profile.name.Contains("Warehouse")).Select(r => {
                var spots = r.entranceDoors == null ? new Vector3[0] : r.instance.GetComponentsInChildren<Transform>().Where(t => t.name.IndexOf("entrance", StringComparison.OrdinalIgnoreCase) >= 0).Select(t => t.position).ToArray();
                int ok = spots.Count(v => NavMesh.SamplePosition(v, out var b, 3, NavMesh.AllAreas) && NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete);
                return $"{r.profile.name.Replace("Room_", "").Replace("Bunker_", "")}@{r.verticalPosition}={ok}/{spots.Length}{(lost.Contains(r) ? "CUT" : "")}"; })));
        int exits = UnityEngine.Object.FindObjectsByType<SosigGrinder>(FindObjectsSortMode.None).Length;
        float cells = NavMesh.CalculateTriangulation() is var mesh ? Area(mesh) : 0;
        var tracked = new System.Collections.Generic.HashSet<Sosig>(level.sosigs.Select(f =>
            (Sosig)AccessTools.Field(typeof(FacilitySosig), "activeSosig").GetValue(f)).Where(s => s));
        string rest = string.Join(", ", Singleton<AIManager>.I.sosigs.Where(s => s && s.team != AIManager.Team.Friendly)
            .GroupBy(s => $"{(tracked.Contains(s) ? "level" : "placed")}/{s.team}/{s.profile.name}").Select(g => $"{g.Count()} {g.Key}"));
        if ((cases[next].EndsWith(",0") || Environment.GetEnvironmentVariable("SHUFFLE_NPCS") != null)) Logger.LogInfo("PROBE left: " + rest);
        if (Environment.GetEnvironmentVariable("SHUFFLE_ROOMS") == "1") Logger.LogInfo("PROBE rooms: " + string.Join(", ", rooms.GroupBy(r => r.profile.name).OrderBy(g => g.Key).Select(g => g.Count() + " " + g.Key.Replace("Room_Bunker_", ""))));
        var box = new Bounds(rooms[0].instance.transform.position, Vector3.zero);
        int missing = 0;
        foreach (var room in rooms) if (room.instance) box.Encapsulate(room.instance.transform.position); else missing++;
        CheckOptions(rooms);
        Logger.LogInfo($"PROBE mines={UnityEngine.Object.FindObjectsByType<PulseMine>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length} points={string.Join(",", VendOPoint.All.Select(v => v.transform.root.name + "/" + (v.GetComponentInParent<RoomInstance>() ? v.GetComponentInParent<RoomInstance>().name : v.name) + (v.Occupied ? "*" : "")))} sockets={string.Join(",", UnityEngine.Object.FindObjectsByType<Vendo>(FindObjectsSortMode.None).Select(v => ((CHIPSocket[])AccessTools.Field(typeof(Vendo), "_chipSockets").GetValue(v)).Length + ":" + v.AttachedCHIPs.Count(c => c)))}");
        int hostile = Singleton<AIManager>.I.sosigs.Count(s => s && s.team != AIManager.Team.Friendly);
        int drones = UnityEngine.Object.FindObjectsByType<Weenie>(FindObjectsSortMode.None).Count(w => w.team != AIManager.Team.Friendly);
        Logger.LogInfo($"PROBE {cases[next]} map={Facility.Run.GetCurrentLevel().GetLevel().displayName.Replace(" ", "")} rooms={rooms.Count} missing={missing} " +
            $"span={box.size.x:0}x{box.size.z:0} hostile={hostile} drones={drones} reached={reached}/{rooms.Count} exits={exits} floor={cells:0}m2 walk={walk:0}m cut={cut} errors={errors} load={now - started:0.0}s");
    }

    void Dump()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        foreach (var map in ContentLoadManager.GetAssetsOfType<FacilityLevel>())
        {
            if (!map || map.layout == null) continue;
            var seen = new System.Collections.Generic.SortedDictionary<string, int>();
            foreach (var field in map.layout.GetType().GetFields(flags))
            {
                var value = field.GetValue(map.layout);
                var group = value as LevelLayoutUtils.EnemyEncounterGroup ?? (value is LevelLayoutUtils.HallEnemies hall ? hall.enemies : null);
                if (group?.choices == null) continue;
                foreach (var choice in group.choices)
                {
                    var encounter = choice.encounter.GetAsset();
                    if (!encounter) continue;
                    foreach (var row in encounter.enemies)
                        foreach (var enemy in row.randomChoice ? row.choices.Select(x => (EnemyEncounter.Enemy)x.GetType().GetFields(flags).First(f => f.FieldType == typeof(EnemyEncounter.Enemy)).GetValue(x)) : new[] { row.enemy })
                        {
                            var profile = enemy.type.ToString().Contains("eenie") ? null : enemy.sosig.GetAsset();
                            object Of(string f) => AccessTools.Field(typeof(Footlong.Content.SosigProfile), f).GetValue(profile);
                            string name = (profile ? $"{profile.name}|{Of("displayName")}|{Of("_role")}|{Of("_family")}|civ={Of("isCivilian")}" : "weenie " + enemy.weenie.source + "/" + enemy.weenie.filterClass + "/" + enemy.weenie.filterTier + "/" + (enemy.weenie.item.IsEmpty ? "" : enemy.weenie.item.RefId)) + "|" + enemy.team + (enemy.neutral ? "|neutral" : "");
                            seen.TryGetValue(name, out int n); seen[name] = n + 1;
                        }
                }
                Logger.LogInfo($"DUMP {map.name} {field.Name} chance={group.spawnChance} encounters={string.Join(",", group.choices.Select(c => (c.encounter.GetAsset() ? c.encounter.GetAsset().name : "?") + "x" + c.weight))}");
            }
            Logger.LogInfo($"DUMP {map.name} ({map.displayName}) {map.layout.GetType().Name}: {string.Join("; ", seen.Select(p => p.Value + "x " + p.Key))}");
        }
    }

    static float Area(NavMeshTriangulation mesh)
    {
        float total = 0;
        for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            total += Vector3.Cross(mesh.vertices[mesh.indices[i + 1]] - mesh.vertices[mesh.indices[i]],
                mesh.vertices[mesh.indices[i + 2]] - mesh.vertices[mesh.indices[i]]).magnitude / 2;
        return total;
    }

    // A picture of the machine's screen, to check that every row fits.
    void Snapshot()
    {
        var screen = page.GetComponentInParent<Canvas>().rootCanvas.GetComponent<RectTransform>();
        var corners = new Vector3[4];
        screen.GetWorldCorners(corners);
        var centre = (corners[0] + corners[2]) / 2;
        var eye = new GameObject("Probe camera").AddComponent<Camera>();
        eye.transform.SetPositionAndRotation(centre - screen.forward * .6f, screen.rotation);
        eye.nearClipPlane = .02f;
        eye.fieldOfView = 2 * Mathf.Atan(Vector3.Distance(corners[0], corners[1]) * .55f / .6f) * Mathf.Rad2Deg;
        var target = new RenderTexture(1100, 1100, 24);
        eye.targetTexture = target;
        eye.Render();
        RenderTexture.active = target;
        var picture = new Texture2D(1100, 1100, TextureFormat.RGB24, false);
        picture.ReadPixels(new Rect(0, 0, 1100, 1100), 0, 0);
        RenderTexture.active = null;
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(Environment.GetEnvironmentVariable("RETUBED_LOGS"), "page.png"), picture.EncodeToPNG());
        Destroy(eye.gameObject);
    }

    // Opens the real settings app in the Hub, moves a slider, waits for the
    // save, then presses the reset button on both pages.
    ConfigPage page;
    float pageAt, pageLimit;
    int pageStep;
    bool CheckPage(float now)
    {
        if (pageStep == 3) return true;
        if (now < pageAt) return false;
        pageAt = now + 1.5f;
        if (pageStep == 0)
        {
            // The machine's screen sleeps until someone uses it. Wake it, let
            // it start, then open the app through the machine as a player does.
            if (!page)
            {
                page = UnityEngine.Object.FindObjectsByType<ConfigPage>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                    .FirstOrDefault(p => p.GetComponentInParent<Footlong.VendOS.VendOS>(true) && p.GetComponentInParent<Vendo>(true));
                if (!page) throw new InvalidOperationException("No settings app in the Hub.");
                pageLimit = now + 20;
                for (var t = page.GetComponentInParent<Footlong.VendOS.VendOS>(true).transform; t; t = t.parent) t.gameObject.SetActive(true);
                return false;
            }
            if (!page.VendOS)
            {
                if (now > pageLimit) throw new TimeoutException("The machine did not start.");
                return false;
            }
            page.VendOS.NavigateAppState(page, null);
            pageStep = 1;
            pageLimit = now + 20;
            return false;
        }
        if (!page.PortInitialized && now < pageLimit) return false;
        string[] keys = page.PortTabs.Keys.Where(k => k.StartsWith("local.retubed.facilityshuffle")).ToArray();
        if (keys.Length != 4) throw new InvalidOperationException("Expected four settings pages, found " + keys.Length);
        if (pageStep == 1)
        {
            foreach (var key in keys)
            {
                var rows = page.PortTabRows(key);
                var labels = rows.Select(r => string.Join("=", r.GetComponentsInChildren<TMPro.TMP_Text>(true).Select(t => t.text)));
                Logger.LogInfo($"PROBE page {page.PortTabs[key].GetComponentInChildren<TMPro.TMP_Text>(true).text}: {string.Join(" | ", labels)}");
                var switches = rows.Select(r => r.GetComponent<Footlong.VendOS.UI.VendOSToggle>()).Where(t => t).ToArray();
                if (switches.Length > 0)
                {
                    Expect(switches.Length == 7 && switches.All(t => t.IsOn), "switch rows");
                    foreach (var t in switches) t.ToggleOff();
                    page.PortTabs[key].onClick.Invoke();
                    continue;
                }
                rows.Select(r => r.GetComponentInChildren<UnityEngine.UI.Slider>(true)).First(s => s).value = key.Contains("Size") ? 43 : key.Contains("NPCs") ? 53 : 133;
            }
            pageStep = 2;
            return false;
        }
        string saved = System.IO.File.ReadAllText(settings.ConfigFilePath);
        var scroll = page.PortInputContainer.GetComponentInParent<UnityEngine.UI.ScrollRect>(true);
        var heights = page.PortTabs.Keys.Select(k => page.PortTabRows(k)?.Count ?? 0).ToArray();
        var view = scroll ? (scroll.viewport ? scroll.viewport : (RectTransform)scroll.transform) : (RectTransform)page.PortInputContainer.parent;
        var tabs = page.PortButtonContainer.GetComponentInParent<UnityEngine.UI.ScrollRect>(true);
        Logger.LogInfo($"PROBE fit tab={page.PortCurrentTab} scroll={(scroll ? scroll.vertical : false)} view={view.rect.height:0} content={((RectTransform)page.PortInputContainer).rect.height:0} rows on each page={string.Join(",", heights)} tabs={page.PortTabs.Count} tabscroll={(tabs ? tabs.vertical : false)}");
        Snapshot();
        Expect(options.All(o => saved.Contains(o + " = false")), "switches not saved");
        bool stored = saved.Contains("Level 1 percent = 40") && saved.Contains("Level 1 percent = 130") && saved.Contains("SoSec guards = 50");
        foreach (var key in keys)
            page.PortTabRows(key).Select(r => r.GetComponentInChildren<UnityEngine.UI.Button>(true)).Last(b => b && b.GetComponentInChildren<TMPro.TMP_Text>(true)?.text == "Reset to defaults").onClick.Invoke();
        int size = (int)settings[new ConfigDefinition("Level size", "Level 1 percent")].BoxedValue;
        int enemies = (int)settings[new ConfigDefinition("Enemies", "Level 1 percent")].BoxedValue;
        if (!stored || size != 0 || enemies != 200) throw new InvalidOperationException($"Settings page failed: saved={stored} size={size} enemies={enemies}");
        Expect(options.All(o => (bool)settings[new ConfigDefinition("Options", o)].BoxedValue), "switches not reset");
        Expect(keys.SelectMany(k => page.PortTabRows(k)).Select(r => r.GetComponent<Footlong.VendOS.UI.VendOSToggle>()).Where(t => t).All(t => t.IsOn), "switch display");
        Logger.LogInfo("PROBE page saved sliders and switches and reset them");
        pageStep = 3;
        return true;
    }
}