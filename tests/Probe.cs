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
        // Each case is "seed,stage,size,enemies".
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
    Facility last;

    void Load(int[] v)
    {
        // Up to 400 is the internal scale used for calibration. Anything larger
        // (or zero) is a floor area, set the way the slider sets it.
        var shared = BepInEx.Bootstrap.Chainloader.PluginInfos["local.retubed.facilityshuffle"].Instance.GetType().Assembly
            .GetType("StageSize").GetField("Shared", BindingFlags.Static | BindingFlags.NonPublic);
        bool scale = v[2] > 0 && v[2] <= 400;
        shared.SetValue(null, scale ? (Func<int>)(() => v[2]) : null);
        if (!scale) settings[new ConfigDefinition("Level floor area", $"Level {v[1] + 1}")].BoxedValue = v[2];
        settings[new ConfigDefinition("Enemies", $"Level {v[1] + 1} percent")].BoxedValue = v[3];
        const string p = "extref://footlong.base/";
        var mode = ContentLoadManager.GetAssetsOfType<FacilityGameMode>().Single(x => x.RefId.ToString() == p + "FacilityGameMode/FGM_Campaign");
        var campaign = ContentLoadManager.GetAssetsOfType<FacilityCampaign>().Single(x => x.RefId.ToString() == p + "FCampaign_Main");
        var scene = ContentLoadManager.GetAssetsOfType<SceneDef>().Single(x => x.RefId.ToString() == p + "SceneDef_Facility");
        var config = new FacilityRun.Config { mode = mode.RefId, campaign = campaign.RefId, isMultiLevelRun = true,
            seed = v[0], randomizeSeed = false, disableRepopulation = true };
        config.loadout = mode.GetLoadouts().Select(x => x.GetAsset()).First(x => x && !x.paid && x.IsUnlocked()).RefId;
        Facility.StartRun(config);
        Facility.Run.currentStage = new FacilityRun.StagePointer(0, v[1]);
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
        if (cases[next].EndsWith(",0")) Logger.LogInfo("PROBE left: " + rest);
        if (Environment.GetEnvironmentVariable("SHUFFLE_ROOMS") == "1") Logger.LogInfo("PROBE rooms: " + string.Join(", ", rooms.GroupBy(r => r.profile.name).OrderBy(g => g.Key).Select(g => g.Count() + " " + g.Key.Replace("Room_Bunker_", ""))));
        var box = new Bounds(rooms[0].instance.transform.position, Vector3.zero);
        int missing = 0;
        foreach (var room in rooms) if (room.instance) box.Encapsulate(room.instance.transform.position); else missing++;
        int hostile = Singleton<AIManager>.I.sosigs.Count(s => s && s.team != AIManager.Team.Friendly);
        int drones = UnityEngine.Object.FindObjectsByType<Weenie>(FindObjectsSortMode.None).Count(w => w.team != AIManager.Team.Friendly);
        Logger.LogInfo($"PROBE {cases[next]} map={Facility.Run.GetCurrentLevel().GetLevel().displayName.Replace(" ", "")} rooms={rooms.Count} missing={missing} " +
            $"span={box.size.x:0}x{box.size.z:0} hostile={hostile} drones={drones} reached={reached}/{rooms.Count} exits={exits} floor={cells:0}m2 walk={walk:0}m cut={cut} errors={errors} load={now - started:0.0}s");
    }

    static float Area(NavMeshTriangulation mesh)
    {
        float total = 0;
        for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            total += Vector3.Cross(mesh.vertices[mesh.indices[i + 1]] - mesh.vertices[mesh.indices[i]],
                mesh.vertices[mesh.indices[i + 2]] - mesh.vertices[mesh.indices[i]]).magnitude / 2;
        return total;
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
        if (keys.Length != 2) throw new InvalidOperationException("Expected two settings pages, found " + keys.Length);
        if (pageStep == 1)
        {
            foreach (var key in keys)
            {
                var rows = page.PortTabRows(key);
                var labels = rows.Select(r => string.Join("=", r.GetComponentsInChildren<TMPro.TMP_Text>(true).Select(t => t.text)));
                Logger.LogInfo($"PROBE page {page.PortTabs[key].GetComponentInChildren<TMPro.TMP_Text>(true).text}: {string.Join(" | ", labels)}");
                rows.Select(r => r.GetComponentInChildren<UnityEngine.UI.Slider>(true)).First(s => s).value = key.Contains("Size") ? 3133 : 133;
            }
            pageStep = 2;
            return false;
        }
        string saved = System.IO.File.ReadAllText(settings.ConfigFilePath);
        bool stored = saved.Contains("Level 1 = 3000") && saved.Contains("Level 1 percent = 130");
        foreach (var key in keys)
            page.PortTabRows(key).Select(r => r.GetComponentInChildren<UnityEngine.UI.Button>(true)).Last(b => b && b.GetComponentInChildren<TMPro.TMP_Text>(true)?.text == "Reset to defaults").onClick.Invoke();
        int size = (int)settings[new ConfigDefinition("Level floor area", "Level 1")].BoxedValue;
        int enemies = (int)settings[new ConfigDefinition("Enemies", "Level 1 percent")].BoxedValue;
        if (!stored || size != 0 || enemies != 200) throw new InvalidOperationException($"Settings page failed: saved={stored} size={size} enemies={enemies}");
        Logger.LogInfo("PROBE page saved both sliders and reset to 0 and 200");
        pageStep = 3;
        return true;
    }
}