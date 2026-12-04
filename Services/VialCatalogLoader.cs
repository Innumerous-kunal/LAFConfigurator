using Newtonsoft.Json;
using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LAFConfigurator.Services
{
    /// <summary>
    /// One entry of vials.json. Kept separate from VialSelectionModel so the file
    /// format does not drag UI state (locked / editable / SC number) into it.
    /// </summary>
    public class VialCatalogEntry
    {
        public string Size { get; set; }
        public string Type { get; set; }

        public double? BodyDia { get; set; }
        public double? NeckDia { get; set; }
        public double? ShoulderHeight { get; set; }
        public double? TotalHeight { get; set; }

        /// <summary>Machine models offering this size; empty/null = all models.</summary>
        public List<string> Models { get; set; } = new List<string>();

        public bool AvailableFor(string model)
        {
            if (Models == null || Models.Count == 0)
                return true;

            return Models.Any(m =>
                string.Equals(m, model, StringComparison.OrdinalIgnoreCase));
        }
    }

    public class VialCatalogFile
    {
        public List<VialCatalogEntry> Vials { get; set; } = new List<VialCatalogEntry>();

        /// <summary>
        /// Vial size -> machine model -> gripper code, from the 'Vial selection logic'
        /// sheet. "-" means the combination is not offered. Moulded and Tubular always
        /// share a value, so this is keyed by size alone.
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> GrippersBySize { get; set; } =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Same shape, for the spray-nozzle code.</summary>
        public Dictionary<string, Dictionary<string, string>> NozzlesBySize { get; set; } =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Loads the standard vial catalogue from vials.json, next to configurator.json
    /// in the project root. Editing that file adds or removes the vials offered in
    /// the parts page - no rebuild needed. Falls back to the built-in list if the
    /// file is missing or unreadable, so the app always starts.
    /// </summary>
    public static class VialCatalogLoader
    {
        private static VialCatalogFile _cache;

        // Read from the exe's OWN folder (the build copies vials.json there) so a deployed folder
        // is self-contained. (Previously walked up to the project root, which breaks in a deployed
        // flat folder; a miss here falls back to the built-in vial list.)
        public static string CatalogPath =>
            Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "vials.json");

        /// <summary>The whole file; loaded once, then cached.</summary>
        private static VialCatalogFile File_
        {
            get
            {
                if (_cache == null)
                    _cache = Load();

                return _cache;
            }
        }

        /// <summary>All catalogue entries; loaded once, then cached.</summary>
        public static List<VialCatalogEntry> Entries => File_.Vials;

        /// <summary>
        /// The gripper code for a vial size on a machine model, or null when the
        /// combination is not offered (the sheet holds "-") or the size is unknown.
        /// </summary>
        public static string GripperFor(string size, string model)
        {
            return LookupCode(File_.GrippersBySize, size, model);
        }

        /// <summary>The spray-nozzle code for a vial size on a model, or null.</summary>
        public static string NozzleFor(string size, string model)
        {
            return LookupCode(File_.NozzlesBySize, size, model);
        }

        /// <summary>
        /// The gripper code that defines a vial size's gripper TYPE, used to derive the
        /// change-part 'gt' digit. Unlike <see cref="GripperFor"/> (which drives whether a
        /// gripper is MOUNTED and so returns null when a model shows "-"), this falls back to
        /// any model that defines a real gripper for the size. The gripper-type digit is a
        /// property of the vial size, not of which machine fits the gripper - e.g. 50/100/250 ml
        /// carry gt=1 (from "20x1x1320" / "20x1x32") even on models that mount no gripper for
        /// them. Returns null only when NO model offers a gripper for the size at all.
        /// </summary>
        public static string GripperTypeCodeForSize(string size, string model)
        {
            // Prefer this model's own gripper when it has one.
            string own = GripperFor(size, model);
            if (!string.IsNullOrWhiteSpace(own))
                return own;

            // Otherwise take the first model that defines a real (non "-") gripper for the size.
            Dictionary<string, string> byModel = RowForSize(File_.GrippersBySize, size);
            if (byModel != null)
            {
                foreach (var kv in byModel)
                {
                    string code = (kv.Value ?? string.Empty).Trim();
                    if (code.Length > 0 && code != "-")
                        return code;
                }
            }

            return null;
        }

        private static string LookupCode(
            Dictionary<string, Dictionary<string, string>> table, string size, string model)
        {
            if (table == null || string.IsNullOrWhiteSpace(size) || string.IsNullOrWhiteSpace(model))
                return null;

            Dictionary<string, string> byModel = RowForSize(table, size);
            if (byModel == null)
                return null;

            string code;
            if (!byModel.TryGetValue(model.Trim(), out code))
                return null;

            // "-" is the sheet's way of saying this size is not available on this
            // model. Treat it as "no part", not as a code to go looking for.
            if (string.IsNullOrWhiteSpace(code) || code.Trim() == "-")
                return null;

            return code.Trim();
        }

        /// <summary>
        /// The model-&gt;code row for a vial size, tolerating spacing differences between the
        /// sheet ("7.5ml", "30ml") and the catalogue keys ("7.5 ml", "30 ml"): tries the exact
        /// key first, then a spaceless, case-folded compare. Without this, a change-part var
        /// row's size ("7.5ml") misses the "7.5 ml" catalogue key and gt comes out 0.
        /// </summary>
        private static Dictionary<string, string> RowForSize(
            Dictionary<string, Dictionary<string, string>> table, string size)
        {
            if (table == null || string.IsNullOrWhiteSpace(size))
                return null;

            Dictionary<string, string> exact;
            if (table.TryGetValue(size.Trim(), out exact))
                return exact;

            string want = NormalizeSizeKey(size);
            foreach (var kv in table)
                if (string.Equals(NormalizeSizeKey(kv.Key), want, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;

            return null;
        }

        private static string NormalizeSizeKey(string s)
        {
            return (s ?? string.Empty).Replace(" ", string.Empty).Trim().ToLowerInvariant();
        }

        /// <summary>Re-reads vials.json (use after editing it while the app runs).</summary>
        public static void Reload()
        {
            _cache = null;
        }

        /// <summary>
        /// Distinct sizes offered for a machine model, in catalogue order. A size
        /// with both a Moulded and a Tubular entry (10, 20, 30 ml) appears once.
        /// </summary>
        public static List<string> SizesFor(string model)
        {
            return Entries
                .Where(e => e.AvailableFor(model))
                .Select(e => e.Size)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>The types (Moulded / Tubular) the catalogue holds for a size.</summary>
        public static List<string> TypesFor(string size)
        {
            if (string.IsNullOrWhiteSpace(size))
                return new List<string>();

            return Entries
                .Where(e => string.Equals(e.Size, size, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Type)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// The catalogue entry for a size, preferring the given type when the size
        /// has more than one. Returns null when the size is not standard.
        /// </summary>
        public static VialCatalogEntry Find(string size, string type = null)
        {
            if (string.IsNullOrWhiteSpace(size))
                return null;

            var forSize = Entries
                .Where(e => string.Equals(e.Size, size, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (forSize.Count == 0)
                return null;

            if (!string.IsNullOrWhiteSpace(type))
            {
                var typed = forSize.FirstOrDefault(e =>
                    string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase));

                if (typed != null)
                    return typed;
            }

            // No type chosen (or no entry for it): fall back to the first listed.
            return forSize[0];
        }

        private static VialCatalogFile Load()
        {
            string path = CatalogPath;

            try
            {
                if (!File.Exists(path))
                {
                    LoggerService.Warning("VialCatalogLoader",
                        "vials.json not found at " + path + "; using the built-in vial list.");
                    return BuiltIn();
                }

                var file = JsonConvert.DeserializeObject<VialCatalogFile>(File.ReadAllText(path));

                if (file?.Vials == null || file.Vials.Count == 0)
                {
                    LoggerService.Warning("VialCatalogLoader",
                        "vials.json has no vials; using the built-in vial list.");
                    return BuiltIn();
                }

                // Newtonsoft builds plain case-sensitive dictionaries, discarding the
                // comparer the property initialiser set. Rebuild them so "250h" and
                // "250H" both resolve.
                file.GrippersBySize = CaseInsensitive(file.GrippersBySize);
                file.NozzlesBySize = CaseInsensitive(file.NozzlesBySize);

                LoggerService.Log("VialCatalogLoader",
                    $"Loaded {file.Vials.Count} standard vials, " +
                    $"{file.GrippersBySize.Count} gripper and {file.NozzlesBySize.Count} nozzle " +
                    $"size mappings from {path}");

                return file;
            }
            catch (Exception ex)
            {
                LoggerService.Error("VialCatalogLoader", ex);
                LoggerService.Warning("VialCatalogLoader",
                    "vials.json could not be read; using the built-in vial list.");
                return BuiltIn();
            }
        }

        private static Dictionary<string, Dictionary<string, string>> CaseInsensitive(
            Dictionary<string, Dictionary<string, string>> source)
        {
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

            if (source == null)
                return result;

            foreach (var outer in source)
            {
                var inner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (outer.Value != null)
                {
                    foreach (var kv in outer.Value)
                        inner[kv.Key] = kv.Value;
                }

                result[outer.Key] = inner;
            }

            return result;
        }

        /// <summary>
        /// Last-resort copy of the catalogue so a bad file cannot break start-up.
        /// Deliberately carries no gripper/nozzle tables: those are large, and a
        /// silently-wrong gripper is worse than a logged "no mapping found".
        /// </summary>
        private static VialCatalogFile BuiltIn()
        {
            return new VialCatalogFile
            {
                Vials = new List<VialCatalogEntry>
            {
                // Mirrors vials.json (values from the 'Vial selection logic' sheet).
                new VialCatalogEntry { Size = "2 ml",   Type = "Tubular", BodyDia = 16.0, NeckDia = 13.0, ShoulderHeight = 23.0, TotalHeight = 33.5 },
                new VialCatalogEntry { Size = "5 ml",   Type = "Tubular", BodyDia = 24.0, NeckDia = 20.0, ShoulderHeight = 26.7, TotalHeight = 37.5 },
                new VialCatalogEntry { Size = "7.5 ml", Type = "Moulded" },
                new VialCatalogEntry { Size = "10 ml",  Type = "Moulded", BodyDia = 24.5, NeckDia = 20.0, ShoulderHeight = 36.0, TotalHeight = 51.0 },
                new VialCatalogEntry { Size = "10 ml",  Type = "Tubular", BodyDia = 24.0, NeckDia = 20.0, ShoulderHeight = 30.8, TotalHeight = 45.0 },
                new VialCatalogEntry { Size = "15 ml",  Type = "Moulded", BodyDia = 25.5, NeckDia = 20.0, ShoulderHeight = 44.0, TotalHeight = 57.5 },
                new VialCatalogEntry { Size = "20 ml",  Type = "Moulded", BodyDia = 32.0, NeckDia = 20.0, ShoulderHeight = 37.0, TotalHeight = 57.5 },
                new VialCatalogEntry { Size = "20 ml",  Type = "Tubular", BodyDia = 30.0, NeckDia = 20.0, ShoulderHeight = 36.5, TotalHeight = 55.0 },
                new VialCatalogEntry { Size = "30 ml",  Type = "Moulded", BodyDia = 38.0, NeckDia = 20.0, ShoulderHeight = 39.5, TotalHeight = 61.5 },
                new VialCatalogEntry { Size = "30 ml",  Type = "Tubular", BodyDia = 29.9, NeckDia = 20.0, ShoulderHeight = 55.1, TotalHeight = 75.0 },
                new VialCatalogEntry { Size = "50 ml",  Type = "Moulded", BodyDia = 44.1, NeckDia = 20.0, ShoulderHeight = 47.8, TotalHeight = 73.0 },
                new VialCatalogEntry { Size = "100 ml", Type = "Moulded", BodyDia = 52.8, NeckDia = 20.0, ShoulderHeight = 63.2, TotalHeight = 97.1 },
                new VialCatalogEntry
                {
                    Size = "250 ml", Type = "Moulded", BodyDia = 66.8, NeckDia = 29.5, ShoulderHeight = 85.0, TotalHeight = 135.0,
                    Models = new List<string> { "120H", "250H" }
                }
            }
            };
        }
    }
}
