using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace EarthGIS
{
    public sealed class CoverageLayer : WorldDrawLayer
    {
        private static Material indexedMaterial;
        private static Material outlineMaterial;

        public override bool VisibleInBackground => false;
        public override bool VisibleWhenLayerNotSelected => false;
        public override bool Visible => base.Visible && EarthMod.State is { Enabled: true, ShowCoverage: true };

        public override IEnumerable Regenerate()
        {
            if (!UnityData.IsInMainThread)
            {
                SetDirty();
                yield break;
            }
            foreach (object step in base.Regenerate()) yield return step;
            if (EarthMod.State is not { Enabled: true } state || state.Packs.Count == 0) yield break;

            indexedMaterial ??= Tint(new Color(0.08f, 0.88f, 0.62f, 0.53f));
            outlineMaterial ??= Tint(new Color(1f, 0.71f, 0.18f, 0.45f));
            var vertices = new List<Vector3>(6);
            for (int i = 0; i < planetLayer.TilesCount; i++)
            {
                var tile = new PlanetTile(i, planetLayer);
                if (tile.Tile.WaterCovered) continue;

                int coverage = state.CoverageAt(EarthMod.Center(tile));
                if (coverage == 0) continue;

                planetLayer.GetTileVertices(tile, vertices);
                var mesh = GetSubMesh(coverage == 2 ? indexedMaterial : outlineMaterial);
                int first = mesh.verts.Count;
                foreach (Vector3 vertex in vertices)
                {
                    mesh.verts.Add(vertex + vertex.normalized * 0.025f);
                    mesh.uvs.Add(Vector3.zero);
                }
                for (int j = 2; j < vertices.Count; j++)
                {
                    mesh.tris.Add(first + j);
                    mesh.tris.Add(first + j - 1);
                    mesh.tris.Add(first);
                }
            }
            FinalizeMesh(MeshParts.All);
        }

        private static Material Tint(Color color)
        {
            Material material = SolidColorMaterials.NewSolidColorMaterial(color, ShaderDatabase.WorldOverlayTransparent);
            material.renderQueue = WorldMaterials.DebugTileRenderQueue;
            return material;
        }
    }

    internal static class CoverageControls
    {
        internal static void Draw(Rect rect, EarthWorld state)
        {
            PackImport.ApplyCompleted();
            string tip = state.Packs.Count == 0 ? "No matching OpenStreetMap packs are installed for this world." :
                "Green: an indexed local OSM chunk at the tile center. Amber: inside a pack outline. " +
                "Unshaded: outside installed OSM coverage.";
            TooltipHandler.TipRegion(rect, tip);
            if (Widgets.ButtonText(rect, state.ShowCoverage ? "GIS coverage: On" : "GIS coverage: Off"))
                state.ShowCoverage = !state.ShowCoverage;
        }
    }

    [HarmonyPatch(typeof(WorldInterface), nameof(WorldInterface.WorldInterfaceOnGUI))]
    internal static class InGameCoverage
    {
        private static void Postfix()
        {
            if (Current.ProgramState != ProgramState.Playing || !WorldRendererUtility.WorldSelected ||
                !Find.WorldCamera.gameObject.activeInHierarchy || Find.UIRoot.screenshotMode.FiltersCurrentEvent ||
                EarthMod.State is not { Enabled: true } state ||
                PlanetLayer.Selected != Find.WorldGrid.Surface) return;

            var panel = new Rect(12, 48, 180, 51);
            Widgets.DrawWindowBackground(panel);
            CoverageControls.Draw(new Rect(panel.x + 9, panel.y + 10, panel.width - 18, 31), state);
        }
    }
}