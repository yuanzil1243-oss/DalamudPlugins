using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Collections.Generic;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using global::Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud
{
    internal static class AtlasRuntime
    {
        internal static readonly HoardAtlas Store = new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NewFolder3", "挖宝地图"));
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FloorKnowledge, Session> Floors = new();
        private static Task writes = Task.CompletedTask;
        internal static Task Pending => writes;
        internal static AtlasPoint[] Get(FloorKnowledge fk) =>
            Floors.TryGetValue(fk, out var session) && session.Load.IsCompletedSuccessfully ? session.Load.Result : [];

        private sealed class Session(AtlasScope scope)
        {
            internal readonly List<AtlasPoint> Seen = [];
            internal readonly Task<AtlasPoint[]> Load = Task.Run(() =>
            {
                try { return Store.Candidates(scope, name => Service.Log.Warning($"[Atlas] Invalid map {name}")); }
                catch (Exception ex) { Service.Log.Warning(ex,"[Atlas] Map unavailable"); return Array.Empty<AtlasPoint>(); }
            });
        }

        internal static unsafe void Observe(FloorKnowledge? fk, InstanceContentDeepDungeon* dd,
            FloorExplorationController runtime, FloorObjectEvidenceSnapshot snapshot)
        {
            if (fk == null || fk.Generation != runtime.Generation || fk.Floor != dd->Floor ||
                fk.DungeonId != dd->DeepDungeonId || !snapshot.Available) return;
            var scope = new AtlasScope(fk.DungeonId,Service.ClientState.TerritoryType,dd->Floor,dd->ActiveLayoutIndex);
            if (!Floors.TryGetValue(fk, out var session))
            {
                session = new Session(scope);
                Floors.Add(fk,session);
            }
            if (snapshot.HoardIndicators.Count + snapshot.BandedChests.Count + snapshot.SightTrapIndicators.Count == 0 ||
                runtime.NormalGraph?.GetCompleteCenters(dd) is not { Count: > 0 } centers) return;
            List<AtlasPoint>? batch = null;
            void Add(Vector3 pos,string kind)
            {
                int room = -1;
                float min = 30*30;
                foreach (var (id,c) in centers)
                {
                    float d = Vector3.DistanceSquared(c,pos);
                    if (d < min && Math.Abs(c.Y-pos.Y) <= 8) { min = d; room = id; }
                }
                var point = new AtlasPoint(scope,room,kind,pos.X,pos.Y,pos.Z,1);
                if (!point.Valid() || session.Seen.Any(prev => HoardAtlas.Same(prev,point))) return;
                session.Seen.Add(point);
                (batch ??= []).Add(point);
            }
            foreach (var h in snapshot.HoardIndicators) Add(h.Object.Position,"Hoard");
            foreach (var h in snapshot.BandedChests) Add(h.Position,"Hoard");
            foreach (var t in snapshot.SightTrapIndicators) Add(t.Position,"Trap");
            if (batch != null)
                writes = writes.ContinueWith(_ =>
                {
                    try { Store.Record(batch); }
                    catch (Exception ex) { Service.Log.Warning(ex,"[Atlas] Unable to save observations"); }
                }, TaskScheduler.Default);
        }
    }

    internal partial class FsdEngine
    {
        private Task<string>? atlasExport;
        private void DrawAtlasExport()
        {
            if (atlasExport is { IsCompleted: true } done)
            {
                atlasExport = null;
                _runLogExportFailed = !done.IsCompletedSuccessfully;
                _runLogExportNotice = _runLogExportFailed ? done.Exception?.GetBaseException().Message ?? "匯出失敗" : done.Result;
            }
            float space = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - ImGui.GetItemRectMax().X;
            if (space > ImGui.CalcTextSize("導出挖寶地圖").X + 36) ImGui.SameLine();
            if (ImGui.Button("導出挖寶地圖##nf3atlas") && atlasExport == null)
            {
                var pending = AtlasRuntime.Pending;
                atlasExport = Task.Run(async () =>
                {
                    await pending;
                    var file = AtlasRuntime.Store.Export();
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true }); }
                    catch (Exception ex) { Service.Log.Warning(ex,"[Atlas] Could not reveal export"); }
                    return "挖寶地圖已匯出至 " + file;
                });
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("左鍵匯出本機實測寶藏和陷阱，不含角色資料。陷阱僅記錄。\n右鍵開啟接收資料夾，解壓朋友的 ZIP 後放入 NF3-Map-*.json。\n下一層讀取並去重，僅在允許盲踩時補充寶藏點。");
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                try
                {
                    Directory.CreateDirectory(AtlasRuntime.Store.Root);
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AtlasRuntime.Store.Root) { UseShellExecute = true });
                }
                catch (Exception ex) { _runLogExportFailed = true; _runLogExportNotice = ex.Message; }
            }
        }
    }
}
