using LAFConfigurator.Models;
using LAFConfigurator.Services.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;

namespace LAFConfigurator.Services.Configurator
{
    /// <summary>
    /// The ONLY place path rules live. Builds:
    ///   StandardRoot \ &lt;Direction&gt; \ Standard parts \ &lt;ModuleFolder&gt;
    /// When the drive or layout changes, this is the one class to fix.
    /// </summary>
    public class PathResolver
    {
        private readonly ConfiguratorConfig _config;
        private readonly string _directionFolder;

        // Caches the resolved path per module folder so the fallback search runs once.
        private readonly Dictionary<string, string> _folderCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Same for part files found by whole-tree search; caches misses (null) too.
        private readonly Dictionary<string, string> _partCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public PathResolver(ConfiguratorConfig config, string productionDirection)
        {
            _config = config;

            _directionFolder = ResolveDirectionFolder(productionDirection);

            LoggerService.Log("PathResolver",
                $"Direction '{productionDirection}' -> folder '{_directionFolder}'");
        }

        public string DirectionFolder => _directionFolder;

        private string ResolveDirectionFolder(string productionDirection)
        {
            string d = (productionDirection ?? string.Empty).Trim();

            if (string.Equals(d, "RH to LH", StringComparison.OrdinalIgnoreCase))
                return _config.RHtoLHFolder;

            // Default to LH to RH so a blank selection still resolves to a real folder.
            return _config.LHtoRHFolder;
        }

        /// <summary>
        /// Absolute path to a module folder. Primary layout is
        /// StandardRoot\Direction\Standard parts\Folder; if that does not exist, the
        /// folder is searched for by name anywhere under StandardRoot. Result cached.
        /// </summary>
        public string ModuleFolder(string moduleFolder)
        {
            if (moduleFolder == null)
                moduleFolder = string.Empty;

            string cached;
            if (_folderCache.TryGetValue(moduleFolder, out cached))
                return cached;

            string resolved = ResolveFolder(moduleFolder);
            _folderCache[moduleFolder] = resolved;
            return resolved;
        }

        private string ResolveFolder(string moduleFolder)
        {
            string root = _config.StandardRoot ?? string.Empty;
            string seg = _config.StandardPartsSegment ?? string.Empty;

            // 1. Primary: Root \ Direction \ Standard parts \ Folder
            string primary = Path.Combine(root, _directionFolder ?? string.Empty, seg, moduleFolder);
            if (Directory.Exists(primary))
                return primary;

            // 2. No direction level: Root \ Standard parts \ Folder
            string noDirection = Path.Combine(root, seg, moduleFolder);
            if (Directory.Exists(noDirection))
            {
                LoggerService.Log("PathResolver", $"'{moduleFolder}' found (no direction level): {noDirection}");
                return noDirection;
            }

            // 3. Directly under root: Root \ Folder
            string direct = Path.Combine(root, moduleFolder);
            if (Directory.Exists(direct))
            {
                LoggerService.Log("PathResolver", $"'{moduleFolder}' found directly under root: {direct}");
                return direct;
            }

            // 4. Search the whole tree, preferring a 'Standard parts' location.
            LoggerService.Warning("PathResolver",
                $"'{moduleFolder}' not at expected paths; searching under StandardRoot.");

            string found = FindFolderUnderRoot(moduleFolder);
            if (found != null)
            {
                LoggerService.Log("PathResolver", $"'{moduleFolder}' found via search: {found}");
                return found;
            }

            LoggerService.Warning("PathResolver",
                $"'{moduleFolder}' not found anywhere under StandardRoot: {root}");

            return primary;   // keep primary so callers log the expected location
        }

        /// <summary>
        /// Finds a folder by name anywhere under StandardRoot. StandardRoot holds BOTH
        /// direction libraries ('Master Library' and 'Master Library RH to LH'), and
        /// add-on folders (Grippers, Spray nozzle) exist in each, so a name match alone is
        /// a coin toss that would hand an RH-to-LH machine the LH-to-RH folder. Preference
        /// order: (1) the current DIRECTION library, tie-broken by a 'Standard parts'
        /// location; (2) the current direction anywhere; (3) any 'Standard parts'
        /// location; (4) the first match. A pick outside the current direction is logged.
        /// </summary>
        private string FindFolderUnderRoot(string folderName)
        {
            string root = _config.StandardRoot;

            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(folderName) || !Directory.Exists(root))
                return null;

            try
            {
                string[] matches =
                    Directory.GetDirectories(root, folderName, SearchOption.AllDirectories);

                if (matches.Length == 0)
                    return null;

                string seg = _config.StandardPartsSegment;
                string direction = _directionFolder ?? string.Empty;

                // Match the direction as a path SEGMENT: 'Master Library' is a prefix of
                // 'Master Library RH to LH', so a plain Contains would accept either.
                string dirNeedle = direction.Length > 0
                    ? Path.DirectorySeparatorChar + direction + Path.DirectorySeparatorChar
                    : null;

                // 1. Current direction + Standard parts.
                foreach (string m in matches)
                    if (IsUnder(m, dirNeedle) && IsUnderSegment(m, seg))
                        return m;

                // 2. Current direction (e.g. an add-on folder, not under Standard parts).
                foreach (string m in matches)
                    if (IsUnder(m, dirNeedle))
                        return m;

                // 3/4. No copy under this direction: keep the old behaviour but SAY SO,
                // because the run is about to use the other direction's folder.
                string fallback = null;
                foreach (string m in matches)
                {
                    if (IsUnderSegment(m, seg))
                    {
                        fallback = m;
                        break;
                    }
                }

                if (fallback == null)
                    fallback = matches[0];

                if (dirNeedle != null)
                    LoggerService.Warning("PathResolver",
                        $"'{folderName}' has no copy under the current direction '{direction}'; using " +
                        $"'{fallback}'. Check this is the right folder for this production direction " +
                        "(add-on parts like Grippers / Spray nozzle should have a copy in the direction library).");

                return fallback;
            }
            catch (Exception ex)
            {
                LoggerService.Error("PathResolver", ex);
                return null;
            }
        }

        /// <summary>True when path contains the given segment (e.g. the current direction folder).</summary>
        private static bool IsUnder(string path, string segmentNeedle)
        {
            return segmentNeedle != null &&
                   path.IndexOf(segmentNeedle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>True when path sits under the 'Standard parts' segment.</summary>
        private static bool IsUnderSegment(string path, string standardPartsSegment)
        {
            return !string.IsNullOrEmpty(standardPartsSegment) &&
                   path.IndexOf(standardPartsSegment, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Finds the file for a part code. The folder path in the sheet (column L / F) is
        /// the authoritative source and is always tried first; when it delivers, nothing
        /// is logged because that is the normal case.
        ///
        /// When it does not, the file is still hunted down - the module folder, then the
        /// whole tree - so a wrong cell never costs a half-hour run. But the fallback is
        /// reported as an ERROR that spells out what the sheet should say, because a path
        /// resolved by searching is a guess: it found a file with the right NAME, which is
        /// not the same as the right FILE when several libraries hold a copy.
        /// </summary>
        public string FindPartFile(string moduleFolder, string partCode, string excelFolder = null)
        {
            if (string.IsNullOrWhiteSpace(partCode))
                return null;

            // 1. The sheet's own path - the only source that is not a guess.
            foreach (string code in CodeVariants(partCode))
            {
                string hit = TryFindIn(excelFolder, code);
                if (hit == null)
                    continue;

                ReportSuffixFix(partCode, code, hit);
                return hit;
            }

            // 2. It did not. Work out exactly why, for the message.
            string reason = DescribeExcelFolderProblem(partCode, excelFolder);

            string usedCode;
            string fallback = FindViaFallback(moduleFolder, partCode, out usedCode);

            if (fallback == null)
            {
                LoggerService.Error("PathResolver",
                    $">>> FILE MISSING  '{partCode}': {reason} It is not in the module folder or " +
                    $"anywhere under StandardRoot ({_config.StandardRoot}) either, so nothing can be " +
                    "inserted for this row.");

                return null;
            }

            // A fallback matched on file NAME only. Accept it only when it sits in a folder
            // consistent with the context the sheet asked for - the run DIRECTION, and (when the
            // sheet's folder names them) the MECHANISM (conveyor/turntable), CATEGORY
            // (standard/non-standard), vial SHAPE (tubular/moulded) and SIZE. A fallback that
            // crosses any of these is a WRONG PART (e.g. an RH-to-LH turntable standard 30 ml part
            // handed to an LH-to-RH conveyor non-standard row) and must be reported, never used -
            // better an explicit "missing" than silently building the wrong machine.
            string mismatch;
            if (!IsFallbackInAskedContext(excelFolder, fallback, out mismatch))
            {
                LoggerService.Error("PathResolver",
                    $">>> WRONG-CONTEXT FALLBACK  '{partCode}': {reason} A file with this code exists, but " +
                    $"ONLY in a folder that contradicts the sheet's {mismatch} - so it is the wrong part and " +
                    $"was NOT used:{Environment.NewLine}" +
                    $"        Rejected file : {fallback}{Environment.NewLine}" +
                    $"        FIX: place the correct '{partCode}' for this direction/mechanism/category/size " +
                    "under the sheet's folder, or correct the folder path / part code. Nothing inserted for this row.");

                return null;
            }

            string correctFolder = Path.GetDirectoryName(fallback);

            string codeNote = string.Equals(usedCode, partCode, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : $"  The part code in the sheet should also be '{usedCode}', not '{partCode}'.";

            LoggerService.Error("PathResolver",
                $">>> EXCEL PATH WRONG  '{partCode}': {reason} The file was located by FALLBACK " +
                $"SEARCH instead, which is a guess - it matched on file name only.{Environment.NewLine}" +
                $"        Taken from : {fallback}{Environment.NewLine}" +
                $"        CORRECT THE SHEET - the folder path cell should read:{Environment.NewLine}" +
                $"        {correctFolder}{codeNote}");

            return fallback;
        }

        /// <summary>
        /// One phrase saying what is wrong with the sheet's folder path, for the message.
        /// </summary>
        private static string DescribeExcelFolderProblem(string partCode, string excelFolder)
        {
            if (string.IsNullOrWhiteSpace(excelFolder))
                return "the sheet gives NO folder path for it (that cell is empty).";

            if (!Directory.Exists(excelFolder))
                return $"the folder path in the sheet does not exist on disk: '{excelFolder}'.";

            return $"the folder path in the sheet exists but does not contain the file: '{excelFolder}'.";
        }

        /// <summary>
        /// The module folder, then the whole tree. Reports which code variant matched so
        /// the caller can tell the operator to fix a missing _INN / _CON suffix too.
        /// </summary>
        private string FindViaFallback(string moduleFolder, string partCode, out string usedCode)
        {
            usedCode = partCode;

            string folder = ModuleFolder(moduleFolder);

            foreach (string code in CodeVariants(partCode))
            {
                string hit = TryFindIn(folder, code);
                if (hit == null)
                    continue;

                usedCode = code;
                return hit;
            }

            foreach (string code in CodeVariants(partCode))
            {
                string hit = FindPartUnderRoot(code);
                if (hit == null)
                    continue;

                usedCode = code;
                return hit;
            }

            return null;
        }

        /// <summary>
        /// The sheet's path was right but the code was missing its suffix. Worth an error
        /// of its own: the file was found, so the run proceeds, but the cell is still wrong
        /// and Excel is storing that code as a number.
        /// </summary>
        private static void ReportSuffixFix(string partCode, string usedCode, string hit)
        {
            if (string.Equals(usedCode, partCode, StringComparison.OrdinalIgnoreCase))
                return;

            LoggerService.Error("PathResolver",
                $">>> EXCEL CODE WRONG  the sheet says '{partCode}', but the file in that folder is " +
                $"'{Path.GetFileName(hit)}'. Used it anyway. CORRECT THE SHEET - the part code cell " +
                $"should read '{usedCode}' (adding the suffix also stops Excel storing it as a number).");
        }

        /// <summary>The code as written, then the suffixed forms if it is digits only.</summary>
        private static IEnumerable<string> CodeVariants(string partCode)
        {
            yield return partCode;

            if (!IsBareNumber(partCode))
                yield break;

            yield return partCode + "_INN";
            yield return partCode + "_CON";
        }

        /// <summary>True when the code is digits only - no _INN / _CON suffix.</summary>
        private static bool IsBareNumber(string partCode)
        {
            foreach (char c in partCode)
            {
                if (!char.IsDigit(c))
                    return false;
            }

            return partCode.Length > 0;
        }

        /// <summary>
        /// Finds partCode.sldasm/.sldprt anywhere under StandardRoot. Cached per part
        /// code (including misses) so the recursive walk runs at most once per part.
        /// </summary>
        private string FindPartUnderRoot(string partCode)
        {
            string cached;
            if (_partCache.TryGetValue(partCode, out cached))
                return cached;

            string result = null;
            string root = _config.StandardRoot;

            if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
            {
                try
                {
                    foreach (string ext in new[] { ".sldasm", ".sldprt" })
                    {
                        string[] matches =
                            Directory.GetFiles(root, partCode + ext, SearchOption.AllDirectories);

                        if (matches.Length > 0)
                        {
                            result = PreferCurrentDirection(partCode, matches);
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LoggerService.Error("PathResolver", ex);
                }
            }

            _partCache[partCode] = result;
            return result;
        }

        /// <summary>
        /// Chooses between several files with the same part code. StandardRoot holds BOTH
        /// direction libraries ('Master Library' and 'Master Library RH to LH'), so every
        /// part exists at least twice and taking the first match is a coin toss - it would
        /// happily hand an RH-to-LH machine the LH-to-RH part. Prefer the library for the
        /// direction this run is building; only fall back to the first match when the
        /// current direction has no copy, and say so.
        /// </summary>
        private string PreferCurrentDirection(string partCode, string[] matches)
        {
            if (matches.Length == 1)
                return matches[0];

            string direction = _directionFolder ?? string.Empty;

            if (direction.Length > 0)
            {
                // Match the folder as a path SEGMENT: 'Master Library' is a prefix of
                // 'Master Library RH to LH', so a plain Contains would accept either.
                string needle = Path.DirectorySeparatorChar + direction + Path.DirectorySeparatorChar;

                foreach (string m in matches)
                {
                    if (m.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    LoggerService.Warning("PathResolver",
                        $"'{partCode}' exists in {matches.Length} places under StandardRoot " +
                        $"(both direction libraries hold a copy); using the '{direction}' one: {m}");

                    return m;
                }
            }

            LoggerService.Warning("PathResolver",
                $"'{partCode}' matches {matches.Length} files under StandardRoot and NONE is under " +
                $"'{direction}'; using: {matches[0]}. Check this is the right part for this " +
                "production direction.");

            return matches[0];
        }

        /// <summary>
        /// True when a name-only fallback file sits in a folder consistent with the context the
        /// sheet asked for. DIRECTION is always enforced (from the run). MECHANISM
        /// (conveyor/turntable), CATEGORY (standard/non-standard), vial SHAPE (tubular/moulded)
        /// and SIZE (Nml) are enforced only when the sheet's own folder names them, so a plain
        /// folder is never over-rejected. On a conflict returns false and sets
        /// <paramref name="mismatch"/> to the dimension that disagreed.
        /// </summary>
        private bool IsFallbackInAskedContext(string askedFolder, string foundPath, out string mismatch)
        {
            mismatch = null;

            string asked = askedFolder ?? string.Empty;
            string found = foundPath ?? string.Empty;

            // DIRECTION: the file must be under the current run's direction library. A copy in
            // the other direction library is a wrong-part substitution. (When both directions
            // hold a copy, PreferCurrentDirection already returned the current-direction one, so
            // this only rejects the case where ONLY the wrong direction has it.)
            string dir = _directionFolder ?? string.Empty;
            if (dir.Length > 0)
            {
                string needle = Path.DirectorySeparatorChar + dir + Path.DirectorySeparatorChar;
                if (found.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    mismatch = $"direction ('{dir}')";
                    return false;
                }
            }

            // MECHANISM.
            if (Crosses(asked, found, "conveyor", "turntable"))
            {
                mismatch = "mechanism (conveyor vs turntable)";
                return false;
            }

            // CATEGORY (handled apart from Crosses because 'non-standard' contains 'standard').
            bool askNon = HasNonStandard(asked), askStd = HasToken(asked, "standard") && !askNon;
            bool fndNon = HasNonStandard(found), fndStd = HasToken(found, "standard") && !fndNon;
            if ((askNon && fndStd) || (askStd && fndNon))
            {
                mismatch = "category (standard vs non-standard)";
                return false;
            }

            // VIAL SHAPE.
            if (Crosses(asked, found, "tubular", "moulded"))
            {
                mismatch = "vial shape (tubular vs moulded)";
                return false;
            }

            // SIZE: a '<n>ml' token present on BOTH sides that disagrees.
            string askMl = MlToken(asked), fndMl = MlToken(found);
            if (askMl != null && fndMl != null &&
                !string.Equals(askMl, fndMl, StringComparison.OrdinalIgnoreCase))
            {
                mismatch = $"size ({askMl}ml vs {fndMl}ml)";
                return false;
            }

            return true;
        }

        /// <summary>The sheet names token A but the file names B (and not A), or vice versa.</summary>
        private static bool Crosses(string asked, string found, string a, string b)
        {
            bool askA = HasToken(asked, a), askB = HasToken(asked, b);
            bool fndA = HasToken(found, a), fndB = HasToken(found, b);

            if (askA && fndB && !fndA) return true;
            if (askB && fndA && !fndB) return true;
            return false;
        }

        private static bool HasToken(string s, string token)
        {
            return (s ?? string.Empty).IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasNonStandard(string s)
        {
            return HasToken(s, "non-standard") || HasToken(s, "non standard");
        }

        /// <summary>The number in a '&lt;n&gt;ml' token (e.g. '30ml' -&gt; "30"), or null.</summary>
        private static string MlToken(string s)
        {
            var m = System.Text.RegularExpressions.Regex.Match(
                s ?? string.Empty, @"(\d+)\s*ml", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Looks for partCode.sldasm/.sldprt inside a single folder.</summary>
        private static string TryFindIn(string folder, string partCode)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return null;

            string[] extensions = { ".sldasm", ".SLDASM", ".sldprt", ".SLDPRT" };

            foreach (string ext in extensions)
            {
                string candidate = Path.Combine(folder, partCode + ext);
                if (File.Exists(candidate))
                    return candidate;
            }

            try
            {
                foreach (string m in Directory.GetFiles(folder, partCode + ".*"))
                {
                    string e = Path.GetExtension(m).ToLowerInvariant();
                    if (e == ".sldasm" || e == ".sldprt")
                        return m;
                }
            }
            catch (Exception ex)
            {
                LoggerService.Error("PathResolver", ex);
            }

            return null;
        }
    }
}
