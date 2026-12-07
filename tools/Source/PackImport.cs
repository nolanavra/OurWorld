using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace EarthGIS
{
    internal sealed class PackImport
    {
        internal static string DataDirectory => Path.Combine(GenFilePaths.SaveDataFolderPath, "EarthGIS");
        internal static string FallbackDirectory
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return string.IsNullOrWhiteSpace(local) ? null : Path.Combine(local, "OurWorld");
            }
        }

        internal static string ToolsDirectory => Path.Combine(EarthMod.Root, "Tools");

        private static PackImport current;
        private readonly Queue<string> messages = new();
        private Task<bool> task;
        private bool reported;

        internal static bool Busy => current?.task.IsCompleted == false;

        internal static string Status
        {
            get
            {
                if (current == null) return "";
                lock (current.messages) return string.Join("\n", current.messages);
            }
        }

        internal static void Start(string region, string snapshot, string[] local)
        {
            if (Busy) return;
            string data = DataDirectory;
            string script = Path.Combine(ToolsDirectory, "fetch_pack.py");
            string fallback = FallbackDirectory;
            var job = new PackImport();
            current = job;
            job.Message("Starting the GIS importer…");
            job.task = Task.Run(() => job.Run(script, data, fallback, region, snapshot, local));
        }

        internal static void ApplyCompleted()
        {
            if (current == null || !current.task.IsCompleted || current.reported) return;
            current.reported = true;
            if (!current.task.Result) Log.Warning("[OurWorld] GIS download failed. " + Status);
            else if (EarthMod.State is { Enabled: true } state) state.RefreshPacks();
        }

        private void Message(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (message.Length > 240) message = message.Substring(0, 237) + "…";
            lock (messages)
            {
                if (messages.Count == 4) messages.Dequeue();
                messages.Enqueue(message);
            }
        }

        private bool Run(string script, string data, string fallback, string region, string snapshot, string[] local)
        {
            try
            {
                if (!File.Exists(script)) throw new FileNotFoundException("The bundled importer is missing. Reinstall OurWorld.");
                var arguments = new List<string> { "-u", script, region, data };
                if (fallback != null) arguments.AddRange(new[] { "--fallback-data-dir", fallback });
                if (snapshot.Length > 0) arguments.AddRange(new[] { "--snapshot", snapshot });
                if (local != null)
                {
                    arguments.Add("--local");
                    arguments.AddRange(local);
                }

                using Process process = StartPython(arguments);
                process.OutputDataReceived += (_, line) => Message(line.Data);
                process.ErrorDataReceived += (_, line) => Message(line.Data);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                if (process.ExitCode == 0) return true;
                Message("Import stopped. See the errors above.");
                return false;
            }
            catch (Exception error) when (EarthMod.DataError(error) || error is Win32Exception or InvalidOperationException)
            {
                Message("Import failed. " + error.Message);
                return false;
            }
        }

        private static Process StartPython(List<string> arguments)
        {
            foreach (string executable in new[] { "py.exe", "python.exe" })
            {
                var launch = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                };
                launch.Environment["PYTHONIOENCODING"] = "utf-8";
                launch.Environment["PYTHONUTF8"] = "1";
                if (executable == "py.exe") launch.ArgumentList.Add("-3");
                foreach (string argument in arguments) launch.ArgumentList.Add(argument);
                try { return Process.Start(launch); }
                catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3) { }
            }
            throw new FileNotFoundException("Install Python 3.11 or newer with the Windows Python Launcher, then restart RimWorld.");
        }
    }

    public sealed class EarthGISSettings : ModSettings
    {
        internal List<SavedCoordinate> Coordinates = new();

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref Coordinates, "savedCoordinates", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) Coordinates ??= new List<SavedCoordinate>();
        }
    }

    public sealed class SavedCoordinate : IExposable
    {
        internal string Name;
        internal string Latitude;
        internal string Longitude;

        public void ExposeData()
        {
            Scribe_Values.Look(ref Name, "name");
            Scribe_Values.Look(ref Latitude, "latitude");
            Scribe_Values.Look(ref Longitude, "longitude");
        }

        internal string Label => $"{Name} ({Latitude}, {Longitude})";
    }

    internal sealed class PackImportOptions
    {
        private string region;
        private string[] regions;
        private bool local = true;
        private string latitude = "";
        private string longitude = "";
        private string width = "10";
        private string snapshot = "";
        private string error = "";
        private string bookmarkName = "";
        private Vector2 scroll;

        internal void Draw(Rect rect)
        {
            PackImport.ApplyCompleted();
            var listing = new Listing_Standard();
            var menu = new Rect(0f, 0f, rect.width - 20f, local ? 740f : 485f);
            Widgets.BeginScrollView(rect, ref scroll, menu);
            listing.Begin(menu);
            listing.Label("Download and index OpenStreetMap data");
            listing.Label("Map storage is outside the Steam Workshop folder.");
            if (listing.ButtonText("Read map download guide")) OpenReadme();
            listing.Label("Downloads the U.S. region extract from Geofabrik. A local window keeps the installed pack smaller. The first import sets up GIS dependencies for Python 3.11 or newer.");
            if (listing.ButtonText(region == null ? "Choose a U.S. state or D.C." : RegionLabel(region)))
            {
                try { regions ??= File.ReadAllLines(Path.Combine(PackImport.ToolsDirectory, "us-regions.txt")); }
                catch (Exception failure) when (EarthMod.DataError(failure))
                {
                    regions = Array.Empty<string>();
                    error = "The region list is missing or unreadable. Reinstall OurWorld.";
                }
                if (regions.Length > 0) Find.WindowStack.Add(new FloatMenu(regions.Where(value => value.Length != 0)
                    .Select(value => new FloatMenuOption(RegionLabel(value), () => region = value)).ToList()));
            }
            listing.CheckboxLabeled("Index only a local window", ref local);
            if (local)
            {
                Field(listing, "Latitude", ref latitude);
                Field(listing, "Longitude", ref longitude);
                Field(listing, "Window width in km (1–100)", ref width);
                DrawBookmarks(listing);
                var tile = Find.WorldInterface?.SelectedTile ?? RimWorld.Planet.PlanetTile.Invalid;
                if (EarthMod.State?.Enabled == true && tile.Valid && tile.Tile.OnSurface &&
                    listing.ButtonText("Use selected world tile’s map center"))
                {
                    var center = EarthMod.State.MapCenter(tile);
                    latitude = center.Lat.ToString("F6", CultureInfo.InvariantCulture);
                    longitude = center.Lon.ToString("F6", CultureInfo.InvariantCulture);
                }
            }
            Field(listing, "Snapshot (optional, YYYY-MM-DD)", ref snapshot);
            listing.Gap(8f);
            if (PackImport.Busy)
                listing.Label("Import running in the background. Keep RimWorld open until it finishes.");
            else if (listing.ButtonText("Download and index"))
                Start();
            if (error.Length > 0) listing.Label(error);
            string status = PackImport.Status;
            if (status.Length > 0) listing.Label(status);
            listing.Gap(8f);
            listing.Label("© OpenStreetMap contributors (ODbL). Installed packs apply to new local maps.");
            listing.End();
            Widgets.EndScrollView();
        }

        private void OpenReadme()
        {
            try
            {
                string path = Path.Combine(EarthMod.Root, "README.txt");
                Find.WindowStack.Add(new MapDownloadReadme(File.ReadAllText(path)));
            }
            catch (Exception failure) when (EarthMod.DataError(failure))
            {
                error = "The map download guide could not be read. Reinstall OurWorld.";
            }
        }

        private void DrawBookmarks(Listing_Standard listing)
        {
            var saved = EarthMod.Settings.Coordinates;
            var row = listing.GetRect(27f);
            if (Widgets.ButtonText(new Rect(row.x, row.y, 186f, row.height),
                "Saved coordinates (" + saved.Count + ")", active: saved.Count > 0))
                Find.WindowStack.Add(new FloatMenu(saved.Select(point => new FloatMenuOption(point.Label, () =>
                {
                    SelectBookmark(point);
                })).ToList()));
            if (Widgets.ButtonText(new Rect(row.x + 194f, row.y, 155f, row.height),
                "Remove a bookmark", active: saved.Count > 0))
                Find.WindowStack.Add(new FloatMenu(saved.Select(point => new FloatMenuOption(point.Label, () =>
                {
                    saved.Remove(point);
                    EarthMod.Settings.Write();
                    if (bookmarkName == point.Name) bookmarkName = "";
                })).ToList()));

            Field(listing, "Bookmark name", ref bookmarkName);
            if (listing.ButtonText("Save current coordinates")) SaveBookmark();
        }

        private void SelectBookmark(SavedCoordinate point)
        {
            latitude = point.Latitude;
            longitude = point.Longitude;
            bookmarkName = point.Name;
            error = "";
        }

        private void SaveBookmark()
        {
            var saved = EarthMod.Settings.Coordinates;
            string name = bookmarkName.Trim();
            if (name.Length == 0 || !Number(latitude, -90, 90, out var lat) ||
                !Number(longitude, -180, 180, out var lon))
            {
                error = "Enter a bookmark name and valid latitude and longitude.";
                return;
            }
            if (saved.Any(point => string.Equals(point.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                error = "That bookmark name already exists. Choose another name or remove the existing bookmark.";
                return;
            }
            saved.Add(new SavedCoordinate { Name = name, Latitude = lat, Longitude = lon });
            saved.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            EarthMod.Settings.Write();
            bookmarkName = name;
            error = "";
        }

        private void Start()
        {
            error = "";
            if (region == null) { error = "Choose a U.S. region first."; return; }
            string date = snapshot.Trim();
            if (date.Length > 0 && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
            {
                error = "Enter a date in YYYY-MM-DD format or leave it blank for the latest extract.";
                return;
            }
            string[] window = null;
            if (local)
            {
                if (!Number(latitude, -89.999, 89.999, out var lat) ||
                    !Number(longitude, -180, 180, out var lon) || !Number(width, 1, 100, out var km))
                {
                    error = "Enter decimal latitude and longitude plus a width of 1 to 100 km.";
                    return;
                }
                window = new[] { lat, lon, km };
            }
            PackImport.Start(region, date, window);
        }

        private static void Field(Listing_Standard listing, string name, ref string value)
        {
            Rect row = listing.GetRect(27f);
            Widgets.Label(new Rect(row.x, row.y + 2, 260f, row.height), name);
            value = Widgets.TextField(new Rect(row.x + 264f, row.y, 150f, 25f), value);
        }

        private static bool Number(string text, double min, double max, out string formatted)
        {
            bool valid = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
                double.IsFinite(value) && value >= min && value <= max;
            formatted = value.ToString("0.########", CultureInfo.InvariantCulture);
            return valid;
        }

        private static string RegionLabel(string slug) => slug == "district-of-columbia" ? "District of Columbia" :
            CultureInfo.InvariantCulture.TextInfo.ToTitleCase(slug.Replace('-', ' '));
    }
    internal sealed class MapDownloadReadme : Window
    {
        private readonly string contents;
        private Vector2 scroll;
        public override Vector2 InitialSize => new Vector2(640f, 630f);

        internal MapDownloadReadme(string contents)
        {
            this.contents = contents;
            doCloseX = true;
            absorbInputAroundWindow = true;
        }

        public override void DoWindowContents(Rect rect)
        {
            using var font = new TextBlock(GameFont.Medium);
            Widgets.Label(new Rect(0, 0, rect.width, 32f), "OurWorld map download guide");
            using var bodyFont = new TextBlock(GameFont.Small);
            var viewport = new Rect(0, 40f, rect.width, rect.height - 40f);
            float textWidth = viewport.width - 20f;
            var content = new Rect(0, 0, textWidth, Text.CalcHeight(contents, textWidth) + 10f);
            Widgets.BeginScrollView(viewport, ref scroll, content);
            Widgets.Label(content, contents);
            Widgets.EndScrollView();
        }
    }
}
