using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LAFConfigurator.Services.Configurator
{
    /// <summary>
    /// Turns a UI MachineConfiguration into an ordered list of modules to run,
    /// by evaluating the rules in configurator.json. No machine-specific logic
    /// lives here: add a machine by adding rules, not code.
    /// </summary>
    public class ModuleResolver
    {
        private readonly ConfiguratorConfig _config;

        public ModuleResolver(ConfiguratorConfig config)
        {
            _config = config;
        }

        public List<ModulePlan> Resolve(MachineConfiguration cfg)
        {
            var fields = BuildFieldMap(cfg);

            LoggerService.Log("ModuleResolver",
                "UI selections: " +
                string.Join(", ", fields.Select(kv => $"{kv.Key}={kv.Value}")));

            var plans = new List<ModulePlan>();

            foreach (var rule in _config.Modules)
            {
                if (!Matches(rule, fields))
                    continue;

                // An Always rule may omit Field entirely; TryGetValue throws on a null key.
                string value = null;
                if (!string.IsNullOrWhiteSpace(rule.Field))
                    fields.TryGetValue(rule.Field, out value);

                if (rule.Always && string.IsNullOrWhiteSpace(rule.Field))
                    value = "always";

                var plan = new ModulePlan
                {
                    Field = string.IsNullOrWhiteSpace(rule.Field) ? "Always" : rule.Field,
                    Value = value,
                    Folder = rule.Folder,
                    SheetName = string.IsNullOrWhiteSpace(rule.Sheet) ? rule.Folder : rule.Sheet,
                    BomSheet = rule.BomSheet,
                    Order = rule.Order,
                    VialDriven = rule.VialDriven,
                    DirectionTag = DirectionTagOf(cfg.ProductionDirection)
                };

                // Carry the skip lists on the plan itself. Looking them up later by
                // Folder+Field breaks when two rules share both (e.g. the two
                // jacking rules, which differ only by the 250ml condition).
                plan.SkipMates.AddRange(rule.SkipMates ?? new List<string>());
                plan.SkipInserts.AddRange(rule.SkipInserts ?? new List<string>());

                ApplyVialBands(rule, plan, cfg);

                // The option is valid but its CAD is not built yet: say so loudly once and
                // ACTUALLY SKIP the module - do NOT add it to the plan. This block used to sit
                // AFTER plans.Add and only logged "will be skipped", so the module was still
                // processed: with 250 ml selected the jacking assembly (201016100012779_INN) was
                // inserted and mated in a 250 ml context whose CAD does not exist yet, and shipped
                // in the master with rebuild errors ("What's Wrong" on open). Skipping for real
                // matches what the log promises.
                if (!string.IsNullOrWhiteSpace(rule.PendingNote))
                {
                    LoggerService.Warning("ModuleResolver",
                        $"*** NOT AVAILABLE YET: {rule.Field}={value} -> {rule.PendingNote} " +
                        "The run continues; this module is SKIPPED (nothing inserted or mated for it). ***");
                    continue;
                }

                plans.Add(plan);

                LoggerService.Log("ModuleResolver",
                    $"MATCH {plan.Field}={value} -> folder '{plan.Folder}', sheet '{plan.SheetName}', order {plan.Order}" +
                    (string.IsNullOrWhiteSpace(plan.VialDriven) ? string.Empty : $" [vial-driven: {plan.VialDriven}]"));
            }

            var ordered = plans.OrderBy(p => p.Order).ToList();

            if (ordered.Count == 0)
                LoggerService.Warning("ModuleResolver", "No modules matched the current UI selection.");

            return ordered;
        }

        /// <summary>Production direction to its sheet-name tag: "LH to RH" -> "LR", "RH to LH" -> "RL".</summary>
        public static string DirectionTagOf(string direction)
        {
            string d = (direction ?? string.Empty).Trim();
            if (string.Equals(d, "LH to RH", StringComparison.OrdinalIgnoreCase)) return "LR";
            if (string.Equals(d, "RH to LH", StringComparison.OrdinalIgnoreCase)) return "RL";
            return string.Empty;
        }

        /// <summary>SkipMates for a resolved plan (captured when the rule matched).</summary>
        public List<string> SkipMatesFor(ModulePlan plan)
        {
            return plan?.SkipMates ?? new List<string>();
        }

        /// <summary>SkipInserts for a resolved plan (captured when the rule matched).</summary>
        public List<string> SkipInsertsFor(ModulePlan plan)
        {
            return plan?.SkipInserts ?? new List<string>();
        }

        /// <summary>
        /// Turns the vial selection into which turntable-guide mates run, PER BAND (not
        /// cumulatively by the largest vial). A band is active when a SELECTED vial falls in
        /// its range (FromMl exclusive, UpToMl inclusive); FromMl defaults to the previous
        /// band's UpToMl. So:
        ///   - only 30 ml selected  -> only the 20-30 band (0-30), not the 5-15 band;
        ///   - any vial 2/5/10/15   -> the 5-15 band AND the 20-30 band (20-30 has FromMl 0,
        ///                             so it is the base the 5-15 guide nests on);
        ///   - only 100 ml          -> only the 50-100 band;
        ///   - 100 ml + a smaller   -> the 50-100 band AND the smaller vial's bands;
        ///   - a LogOnly band (250) -> never fitted, only logged.
        /// With no vials selected, none run.
        /// </summary>
        private static void ApplyVialBands(
            ModuleRule rule, ModulePlan plan, MachineConfiguration cfg)
        {
            // RH to LH numbers its turntable guides differently (separate 2 ml guide), so it
            // needs its own band ranges. Use the RH list when this is an RH-to-LH run AND the
            // rule supplies one; otherwise the default (LH) list serves both directions.
            bool isRhToLh = string.Equals(
                (cfg.ProductionDirection ?? string.Empty).Trim(), "RH to LH",
                StringComparison.OrdinalIgnoreCase);

            List<VialBandMate> source =
                (isRhToLh && rule.CumulativeMatesByVialSizeRHtoLH != null &&
                 rule.CumulativeMatesByVialSizeRHtoLH.Count > 0)
                    ? rule.CumulativeMatesByVialSizeRHtoLH
                    : rule.CumulativeMatesByVialSize;

            if (source == null || source.Count == 0)
                return;

            LoggerService.Log("ModuleResolver",
                $"   VIAL BANDS: using the {(source == rule.CumulativeMatesByVialSizeRHtoLH ? "RH-to-LH" : "LH-to-RH (default)")} " +
                "guide band ranges for this run.");

            // The selected vial sizes as (original string, numeric ml) pairs - the string is
            // kept so an active guide can be copied into a per-vial output folder by its label.
            var vials = new List<KeyValuePair<string, double>>();
            foreach (string s in cfg.VialSizes ?? new List<string>())
            {
                double ml;
                if (TryNumber(s, out ml))
                    vials.Add(new KeyValuePair<string, double>(s, ml));
            }
            var sizes = vials.Select(v => v.Value).ToList();

            var bands = source
                .Where(b => !string.IsNullOrWhiteSpace(b.Sr))
                .OrderBy(b => b.UpToMl)
                .ToList();

            double previousBandTop = 0;

            foreach (VialBandMate band in bands)
            {
                double from = band.FromMl ?? previousBandTop;

                // Active when a SELECTED vial falls in this band's own range (from, UpToMl].
                bool inRange = sizes.Any(v => v > from && v <= band.UpToMl);

                if (band.LogOnly)
                {
                    // Never fitted; just say so when a vial lands here (e.g. 250 ml).
                    // VialBandSkips (not SkipMates) so it only skips the GUIDE row, never a
                    // structural mate that happens to reuse this Sr in some direction sheet.
                    plan.VialBandSkips.Add(band.Sr);

                    if (inRange)
                        LoggerService.Log("ModuleResolver",
                            $"   VIAL BAND {band.Sr} ({from}-{band.UpToMl} ml): LOG ONLY - a selected vial " +
                            "falls in this band, but this guide is not fitted; doing nothing.");
                }
                else if (inRange)
                {
                    plan.AutoInsertForMates.Add(band.Sr);

                    // Record WHICH selected vials activated this guide, so each gets its own
                    // per-vial copy of the guide in the output ("Turntable guide change parts\<size>").
                    double bandFrom = from;
                    double bandTo = band.UpToMl;
                    var triggering = vials
                        .Where(v => v.Value > bandFrom && v.Value <= bandTo)
                        .Select(v => v.Key)
                        .ToList();
                    if (triggering.Count > 0)
                        plan.GuideBandVialSizes[band.Sr] = triggering;

                    LoggerService.Log("ModuleResolver",
                        $"   VIAL BAND {band.Sr} ({from}-{band.UpToMl} ml): ACTIVE " +
                        $"(selected vial(s): {string.Join(", ", triggering)}).");
                }
                else
                {
                    // Guide band for a vial size not selected: skip the GUIDE row only.
                    plan.VialBandSkips.Add(band.Sr);

                    LoggerService.Log("ModuleResolver",
                        $"   VIAL BAND {band.Sr} ({from}-{band.UpToMl} ml): not needed " +
                        "(no selected vial in this band).");
                }

                previousBandTop = band.UpToMl;
            }
        }

        //------------------------------------------------------

        /// <summary>
        /// The machine configuration flattened to a case-insensitive field -> value map
        /// (InfeedMechanism -> "Turntable", TankCount -> "1", ...). Public so the planner
        /// can evaluate row-level mate conditions against the same fields the module rules use.
        /// </summary>
        public static Dictionary<string, string> BuildFieldMap(MachineConfiguration cfg)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // 120H / 250H / 400H - decides gripper and spray-nozzle variants,
                // and which vial sizes are offered at all.
                { "Model",               cfg.Model },
                { "ProductionDirection", cfg.ProductionDirection },
                { "InfeedMechanism",     cfg.InfeedMechanism },
                { "TankCount",           cfg.TankCount.ToString() },
                { "ControlUnit",         cfg.ControlUnit },
                { "CeilingHeight",       cfg.CeilingHeight },
                { "TransportHeight",     cfg.TransportHeight },
                { "ExhaustValveType",    cfg.ExhaustValveType },
                { "UtilityValveMake",    cfg.UtilityValveMake },
                { "FilterHousingMake",   cfg.FilterHousingMake },
                // Pre-filter Yes/No (ExhaustBlowerFilter). "No" (or unset) drops the Pre-filter
                // module via SkipWhenField in configurator.json - nothing inserted/mated.
                { "PreFilter",           cfg.ExhaustBlowerFilter == true ? "Yes" : "No" },
            };

            // LAF rules use the existing resolver and planner, with normalized engineering inputs.
            map["Machine"] = cfg.Machine;
            map["PreFilterSize"] = cfg.PreFilterSize;
            map["MainFilter"] = cfg.MainFilter;
            map["AirCleanlinessClass"] = cfg.AirCleanlinessClass;
            map["AirflowVelocity"] = cfg.AirflowVelocity;
            map["MainBodyMaterial"] = cfg.MainBodyMaterial;
            map["WorktableMaterial"] = cfg.WorktableMaterial;
            map["SideWallMaterial"] = cfg.SideWallMaterial;
            double normalized;
            if (ConfigurationValidator.TryDimensionMm(cfg.WorkingWidth, cfg.WorkingWidthUnit, out normalized))
                map["WorkingWidthMm"] = normalized.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (ConfigurationValidator.TryDimensionMm(cfg.WorkingDepth, cfg.WorkingDepthUnit, out normalized))
                map["WorkingDepthMm"] = normalized.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (ConfigurationValidator.TryDimensionMm(cfg.WorkingHeight, cfg.WorkingHeightUnit, out normalized))
                map["WorkingHeightMm"] = normalized.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (ConfigurationValidator.TryDimensionMm(cfg.WorkingSurfaceHeight, cfg.WorkingSurfaceHeightUnit, out normalized))
                map["WorkingSurfaceHeightMm"] = normalized.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (ConfigurationValidator.TryAirflowCfm(cfg.AirflowVolume, cfg.AirflowVolumeUnit, out normalized))
                map["AirflowVolumeCfm"] = normalized.ToString(System.Globalization.CultureInfo.InvariantCulture);

            AddVialFields(cfg, map);

            return map;
        }

        /// <summary>
        /// Derives rule-usable fields from the vial sizes chosen on the parts page,
        /// so configurator.json can branch on the vial selection:
        ///   Has250mlVial  "Yes"/"No"  - jacking assembly variant
        ///   MaxVialSizeMl  number     - largest size selected (for the cumulative
        ///                               turntable-guide rule)
        /// Sizes arrive as display text ("2 ml", "250 ml"); the number is parsed out.
        /// </summary>
        private static void AddVialFields(MachineConfiguration cfg, Dictionary<string, string> map)
        {
            var sizes = cfg.VialSizes ?? new List<string>();

            double max = 0;
            bool has250 = false;

            foreach (string size in sizes)
            {
                double ml;
                if (!TryNumber(size, out ml))
                    continue;

                if (ml > max)
                    max = ml;

                if (Math.Abs(ml - 250) < 0.001)
                    has250 = true;
            }

            map["Has250mlVial"] = has250 ? "Yes" : "No";
            map["MaxVialSizeMl"] = max.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Bare/marker condition values we recognise as real gates, mapped to the config
        /// field they test. Only these tokens can cause a row to be skipped in the bare form;
        /// anything else is treated as documentation and the row applies. The explicit
        /// "Field = Value" form works for ANY field and needs no entry here. Extend as needed.
        /// </summary>
        private static readonly Dictionary<string, string> _bareGateValueToField =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Conveyor",  "InfeedMechanism" },
                { "Turntable", "InfeedMechanism" },
            };

        /// <summary>
        /// Evaluates a row-level mate condition (MateRow.Condition) against the machine's
        /// fields. Two accepted forms:
        ///   explicit:  "InfeedMechanism = Conveyor"  /  "InfeedMechanism &lt;&gt; Conveyor" (or !=)
        ///   bare:      "Conveyor"  (is that value selected on any field?)  /  "NOT Conveyor"
        /// Blank condition = always applies. An unknown field FAILS OPEN (applies + warns) so a
        /// needed mate is never silently dropped by a typo. 'reason' explains the verdict for the log.
        /// </summary>
        public static bool RowConditionMatches(string condition, Dictionary<string, string> fields, out string reason)
        {
            reason = "always";
            if (string.IsNullOrWhiteSpace(condition))
                return true;

            string cond = condition.Trim();

            // Explicit "Field op Value" form.
            string op = null;
            if (cond.IndexOf("<>", StringComparison.Ordinal) >= 0) op = "<>";
            else if (cond.IndexOf("!=", StringComparison.Ordinal) >= 0) op = "!=";
            else if (cond.IndexOf("==", StringComparison.Ordinal) >= 0) op = "==";
            else if (cond.IndexOf('=') >= 0) op = "=";

            if (op != null)
            {
                int i = cond.IndexOf(op, StringComparison.Ordinal);
                string field = cond.Substring(0, i).Trim();
                string want = cond.Substring(i + op.Length).Trim();

                string have;
                if (!fields.TryGetValue(field, out have))
                {
                    reason = $"unknown field '{field}' in condition '{condition}' - applying the row anyway";
                    return true;   // fail open
                }

                bool equal = string.Equals((have ?? string.Empty).Trim(), want,
                                           StringComparison.OrdinalIgnoreCase);
                bool wantEqual = (op == "=" || op == "==");
                bool result = wantEqual ? equal : !equal;
                reason = $"{field}={have} {(result ? "satisfies" : "does not satisfy")} '{condition}'";
                return result;
            }

            // Bare form: "Value" (present?) or "NOT Value" / "!Value" (absent?).
            bool negated = false;
            string token = cond;
            if (token.StartsWith("NOT ", StringComparison.OrdinalIgnoreCase))
            { negated = true; token = token.Substring(4).Trim(); }
            else if (token.StartsWith("!"))
            { negated = true; token = token.Substring(1).Trim(); }

            // Only a RECOGNISED gate value may drive a skip. This keeps the bare/marker form
            // from misreading a documentation marker on some other sheet ("If 250ml vial size
            // is selected") as a real condition: unknown tokens FAIL OPEN (the row applies).
            string gateField;
            if (!_bareGateValueToField.TryGetValue(token, out gateField))
            {
                reason = $"unrecognised marker value '{token}' in condition '{condition}' - applying the row anyway";
                return true;   // fail open
            }

            string current;
            fields.TryGetValue(gateField, out current);
            bool selected = string.Equals((current ?? string.Empty).Trim(), token,
                                          StringComparison.OrdinalIgnoreCase);

            bool applies = negated ? !selected : selected;
            reason = $"{gateField}={current}: '{token}' is {(selected ? "selected" : "not selected")} => '{condition}' {(applies ? "met" : "not met")}";
            return applies;
        }

        private static bool Matches(ModuleRule rule, Dictionary<string, string> fields)
        {
            if (!MatchesPrimary(rule, fields))
                return false;

            // Cross-field guard: DROP this module when another selection supersedes it -
            // e.g. the default Utilities tank is skipped when UtilityValveMake=Gemu (the
            // Gemu utilities tank comes from its own sheet). Empty SkipWhenField = no guard.
            if (!string.IsNullOrWhiteSpace(rule.SkipWhenField))
            {
                string other;
                fields.TryGetValue(rule.SkipWhenField, out other);

                if (string.Equals((other ?? string.Empty).Trim(),
                        (rule.SkipWhenIs ?? string.Empty).Trim(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    LoggerService.Log("ModuleResolver",
                        $"SKIP MODULE {rule.Field}={rule.Is} (folder '{rule.Folder}'): superseded because " +
                        $"{rule.SkipWhenField}={other}.");
                    return false;
                }
            }

            return true;
        }

        private static bool MatchesPrimary(ModuleRule rule, Dictionary<string, string> fields)
        {
            // Grippers, spray nozzles and starwheel change parts are fitted to every
            // machine. There is no Field=Value that turns them on; the choice of WHICH
            // rows apply is made per-row from the vial table, not here.
            if (rule.Always)
                return true;

            string raw;
            if (!fields.TryGetValue(rule.Field, out raw))
            {
                LoggerService.Warning("ModuleResolver",
                    $"Rule references unknown field '{rule.Field}'.");
                return false;
            }

            if (rule.Is != null)
                return string.Equals((raw ?? string.Empty).Trim(), rule.Is.Trim(),
                    StringComparison.OrdinalIgnoreCase);

            if (rule.LessThan.HasValue)
            {
                double v;
                return TryNumber(raw, out v) && v < rule.LessThan.Value;
            }

            if (rule.AtLeast.HasValue)
            {
                double v;
                return TryNumber(raw, out v) && v >= rule.AtLeast.Value;
            }

            if (rule.GreaterThan.HasValue)
            {
                double v;

                // A blank/non-numeric height means the operator left the field empty; the
                // module must NOT be fitted on a guess. Say so once instead of failing quietly.
                if (!TryNumber(raw, out v))
                {
                    LoggerService.Warning("ModuleResolver",
                        $"Field '{rule.Field}' is '{raw}', which is not a number, so the " +
                        $"'more than {rule.GreaterThan.Value}' rule (folder '{rule.Folder}') cannot be " +
                        "evaluated; the module is NOT fitted.");
                    return false;
                }

                return v > rule.GreaterThan.Value;
            }

            LoggerService.Warning("ModuleResolver",
                $"Rule for field '{rule.Field}' has no condition (Is/LessThan/AtLeast/GreaterThan).");
            return false;
        }

        /// <summary>Extracts the first number from text like "3000 mm" or "920".</summary>
        private static bool TryNumber(string text, out double value)
        {
            value = 0;

            if (string.IsNullOrWhiteSpace(text))
                return false;

            Match m = Regex.Match(text, @"-?\d+(\.\d+)?");
            return m.Success && double.TryParse(m.Value, out value);
        }
    }
}
