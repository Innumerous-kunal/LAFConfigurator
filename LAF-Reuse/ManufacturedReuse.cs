using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LAFConfigurator.Services.Reuse
{
    public enum Outcome { Review, Reuse, RequestCode }

    // Populate from verified file properties and the current PDM record, never from filenames alone.
    public sealed class Part
    {
        public string Machine, Component, Material, Finish, Specification, Configuration;
        // Names include units. The host supplies the required names from the component rule.
        public string[] RequiredInputs;
        public readonly Dictionary<string,string> Inputs = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);

        public void SetNumber(string name, decimal value)
        {
            Inputs.Add(name, value.ToString("G29", System.Globalization.CultureInfo.InvariantCulture));
        }

        internal bool HasFields
        {
            get { return Inputs.Count > 0 && Inputs.All(x => !String.IsNullOrWhiteSpace(x.Key)
                && x.Key.All(c => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_')
                && !String.IsNullOrWhiteSpace(x.Value)); }
        }

        internal bool ValidRequest
        {
            get { return Complete && RequiredInputs != null && RequiredInputs.Length == Inputs.Count
                && new HashSet<string>(RequiredInputs, StringComparer.Ordinal).SetEquals(Inputs.Keys)
                && RequiredInputs.Distinct(StringComparer.Ordinal).Count() == RequiredInputs.Length; }
        }

        public string FileName, PartNumber, VaultIdentity, Version, Drawing, DrawingVersion;
        public bool Generated, Manufactured, Approved, DrawingApproved, DrawingReferencesPart;
        public bool CurrentVerified, DrawingCurrentVerified, CheckedOut, DrawingCheckedOut;
        public bool EligibleFamily { get { return Machine == "LAF" || Machine == "FFU"; } }
        public bool Complete { get { return HasFields && new[]{Component, Material, Finish, Specification, Configuration}
            .All(x => !String.IsNullOrWhiteSpace(x)); } }
        public string Key
        {
            get
            {
                if (!Complete) throw new InvalidOperationException("Missing manufacturing specifications");
                var fields = new[]{Component, Material, Finish, Specification, Configuration}
                    .Concat(Inputs.OrderBy(x => x.Key, StringComparer.Ordinal)
                        .SelectMany(x => new[]{x.Key, x.Value}));
                return "INPUT2|" + String.Join("|", fields
                    .Select(x => Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Trim()))));
            }
        }
        public Dictionary<string,string> Tags()
        {
            if (!ValidRequest || !EligibleFamily || !Manufactured || !Generated) throw new InvalidOperationException();
            var tags = new Dictionary<string,string> {
                {"INN_GENERATED","YES"},{"INN_MACHINE",Machine},{"INN_COMPONENT",Component},
                {"INN_MATERIAL",Material},{"INN_FINISH",Finish},{"INN_SPEC",Specification},
                {"INN_CONFIGURATION", Configuration},{"INN_REUSE_KEY",Key},{"INN_TYPE","MANUFACTURED"}
            };
            foreach (var item in Inputs) tags.Add("INN_INPUT_" + item.Key, item.Value.Trim());
            return tags;
        }
    }

    public sealed class Decision
    {
        public readonly Outcome Action;
        public readonly string Reason;
        public readonly Part Match;
        internal Decision(Outcome action, string reason, Part match = null)
        { Action=action; Reason=reason; Match=match; }
    }

    public static class ManufacturedReuse
    {
        static Decision Hold(string why) { return new Decision(Outcome.Review,why); }
        // A complete listing must cover BOTH product families in the dedicated vault folder.
        // No match is a request for a reservation, never permission to issue a number directly.
        public static Decision Decide(Part wanted, IEnumerable<Part> listing, bool complete)
        {
            if(wanted==null || !wanted.Manufactured || !wanted.Generated || !wanted.EligibleFamily ||
                !wanted.ValidRequest) return Hold("Invalid request or outside generated LAF/FFU scope");
            if(!complete || listing==null) return Hold("Unverified vault coverage");
            Part hit=null;
            try
            {
                foreach(var p in listing)
                {
                    if(p==null) return Hold("Unreadable record");
                    if(!p.Generated || !p.Manufactured || !p.EligibleFamily) continue;
                    if(!p.Complete || !p.CurrentVerified || p.CheckedOut) return Hold("Incomplete or stale generated record");
                    if (!String.Equals(p.Component.Trim(), wanted.Component.Trim(), StringComparison.Ordinal)) continue;
                    if (!new HashSet<string>(wanted.RequiredInputs, StringComparer.Ordinal).SetEquals(p.Inputs.Keys))
                        return Hold("Missing or unexpected component inputs");
                    if (p.Key != wanted.Key) continue;
                    if(!p.Approved || !p.DrawingApproved || !p.DrawingCurrentVerified ||
                       p.DrawingCheckedOut || !p.DrawingReferencesPart)
                        return Hold("Matching part or drawing awaits verification or approval");
                    if(new[]{p.VaultIdentity,p.Version,p.PartNumber,p.FileName,p.Drawing,p.DrawingVersion}
                        .Any(String.IsNullOrWhiteSpace) ||
                       !String.Equals(Path.GetExtension(p.FileName),".sldprt",StringComparison.OrdinalIgnoreCase) ||
                       !String.Equals(Path.GetExtension(p.Drawing),".slddrw",StringComparison.OrdinalIgnoreCase) ||
                       !String.Equals(Path.GetFileNameWithoutExtension(p.FileName),p.PartNumber,StringComparison.OrdinalIgnoreCase))
                        return Hold("Verify filename, Part number, drawing and versions");
                    if(hit!=null) return Hold("Multiple matching records");
                    hit=p;
                }
            }
            catch(Exception ex) { return Hold("Search or comparison failed: "+ex.Message); }
            return hit==null ? new Decision(Outcome.RequestCode,"Reserve and recheck before numbering")
                : new Decision(Outcome.Reuse,"Approved part and drawing; regenerate applicable exports",hit);
        }

        // Invoke only after acquiring a shared, exclusive reservation and refreshing the listing.
        public static void WriteReport(string path,IEnumerable<KeyValuePair<string,Decision>> rows)
        {
            using(var output=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write),Encoding.UTF8))
            {
                output.WriteLine("Component,Decision,Part number,Vault ID,Version,Drawing,Drawing version,Reason");
                foreach(var row in rows)
                {
                    var d=row.Value;var p=d.Match;
                    output.WriteLine(String.Join(",",new[]{row.Key,d.Action.ToString(),p?.PartNumber,
                        p?.VaultIdentity,p?.Version,p?.Drawing,p?.DrawingVersion,d.Reason}.Select(Cell)));
                }
            }
        }
        static string Cell(string value)
        {
            string s=(value??"").Replace("\r"," ").Replace("\n"," ").Replace("\t"," ");
            return "\"" + ("=+-@".Contains(s.TrimStart().FirstOrDefault()) ? "'" : "") + s.Replace("\"","\"\"") + "\"";
        }
    }
}
