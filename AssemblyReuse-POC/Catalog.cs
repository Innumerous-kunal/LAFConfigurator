using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

record Inputs(int Width, int Depth, int Height, int SurfaceHeight, int Velocity, int Volume, int Cleanliness)
{
    public int[] Values() => [Width, Depth, Height, SurfaceHeight, Velocity, Volume, Cleanliness];
    public void Validate()
    {
        if (Values().Any(n => n <= 0)) throw new InvalidDataException("Enter positive whole numbers for all seven inputs.");
    }
}

record Entry(int Schema, string Code, string WorkOrder, DateTimeOffset Created, Inputs Inputs);
record Item(Entry Record, string Assembly, string Origin = "Local trial")
{
    public string Code => Record.Code;
    public string WorkOrder => Record.WorkOrder;
    public Inputs Inputs => Record.Inputs;
    public string Date => Record.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
record Inventory(List<Item> Rows, List<string> Issues)
{
    public Item[] Matches(Inputs values, Action<string> report = null)
    {
        (string Name, Func<Inputs,int> Read)[] fields = [
            ("Width", x=>x.Width), ("Depth", x=>x.Depth), ("Height", x=>x.Height),
            ("Surface height", x=>x.SurfaceHeight), ("Velocity", x=>x.Velocity),
            ("Volume", x=>x.Volume), ("Cleanliness", x=>x.Cleanliness)
        ];
        var candidates = Rows.ToList();
        foreach (var field in fields)
        {
            if (candidates.Count == 0) break;
            int expected = field.Read(values);
            candidates.RemoveAll(row => field.Read(row.Inputs) != expected);
            report?.Invoke($"{field.Name} {candidates.Count}");
        }
        return candidates.ToArray();
    }
}
record Outcome(Item[] Matches, string Created);

class Catalog(string root, VaultSettings settings=null)
{
    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false
    };
    public const string Prefix = "VLAF-POC-";
    public static bool IsTrial(string path) => Path.GetFileName(path).StartsWith(Prefix,StringComparison.OrdinalIgnoreCase);
    public string Generated => settings?.Assemblies ?? Path.Combine(root, "Generated");
    public string Records => settings?.JsonFolder ?? Path.Combine(root, "Configurations");
    public Catalog() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VLAF-PDM-Trial")) {}
    public string Home => root;
    public void Log(string message)
    {
        Directory.CreateDirectory(root);
        File.AppendAllText(Path.Combine(root,"Generation.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
    }
    public static Entry ReadRecord(string path, byte[] json)
    {
        var entry = JsonSerializer.Deserialize<Entry>(json, Format);
        if (entry?.Schema != 1 || entry.Inputs == null || string.IsNullOrWhiteSpace(entry.WorkOrder) ||
            entry.Created == default || string.IsNullOrWhiteSpace(entry.Code) ||
            !entry.Code.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid schema, metadata or assembly code.");
        entry.Inputs.Validate();
        return entry;
    }

    void CheckFolders()
    {
        if(settings==null)
        {
            Directory.CreateDirectory(Generated);
            Directory.CreateDirectory(Records);
        }
        else if(!Directory.Exists(Generated) || !Directory.Exists(Records))
            throw new DirectoryNotFoundException("Open both output folders in the local PDM view before running the trial.");
    }
    public Inventory Scan(ISet<string> registered=null)
    {
        CheckFolders();
        Inventory result = new([], []);
        // Never treat an arbitrary cached vault file as an unpublished local design.
        var markers = settings==null ? Directory.EnumerateFiles(Records,Prefix+"*.json")
            : Directory.Exists(root) ? Directory.EnumerateFiles(root,Prefix+"*.draft") : Array.Empty<string>();
        foreach(var marker in markers.OrderDescending())
        {
            var code=Path.GetFileNameWithoutExtension(marker);
            if(registered?.Contains(code)==true) continue;
            var path=Path.Combine(Records,code+".json");
            try
            {
                var entry=ReadRecord(path,File.ReadAllBytes(path));
                var assembly=Path.Combine(Generated,code,code+".SLDASM");
                if (!File.Exists(assembly) || new FileInfo(assembly).Length==0)
                    throw new InvalidDataException("Missing or empty "+assembly);
                result.Rows.Add(new(entry,assembly,"Local draft"));
            }
            catch(Exception e) { result.Issues.Add(Path.GetFileName(path)+" — "+e.Message); }
        }
        if(settings==null)
            foreach (var dir in Directory.EnumerateDirectories(Generated,Prefix+"*"))
                if (!File.Exists(Path.Combine(Records,Path.GetFileName(dir)+".json")) && !File.Exists(Path.Combine(root,Path.GetFileName(dir)+".failed")))
                    result.Issues.Add("Unrecorded assembly folder " + dir);
        return result;
    }

    public Outcome Generate(Inputs inputs, string wo, Action<string,string> build, Func<Inventory> search = null)
    {
        inputs.Validate();
        if (string.IsNullOrWhiteSpace(wo)) throw new InvalidDataException("Enter the work order number.");
        Directory.CreateDirectory(root);
        CheckFolders();
        using var guard = File.Open(Path.Combine(root,"generation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var inventory = search == null ? Scan() : search();
        if (inventory.Issues.Count > 0) throw new InvalidDataException("Generation blocked. Review history.\n"+string.Join("\n",inventory.Issues.Take(4)));
        var hits = inventory.Matches(inputs);
        if (hits.Length > 0)
        {
            Log("Stopped on match for " + wo + " " + string.Join(", ",hits.Select(x=>x.Code)));
            return new(hits,null);
        }
        int number = 1;
        string code, folder;
        do {
            code = settings==null ? $"{Prefix}{number++:D3}" : Prefix+Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            folder = Path.Combine(Generated, code);
        } while (Directory.Exists(folder) || File.Exists(folder) || File.Exists(Path.Combine(Records,code+".json")) ||
                 inventory.Rows.Any(row=>row.Code.Equals(code,StringComparison.OrdinalIgnoreCase)));
        Log($"Building {code} for {wo}: {inputs}");
        Directory.CreateDirectory(folder);
        try
        {
            build(folder,code);
            if (new FileInfo(Path.Combine(folder,code+".SLDASM")).Length == 0) throw new IOException("Empty assembly");
            var path = Path.Combine(Records,code+".json");
            using(var temp=new FileStream(path+".tmp",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(temp,new Entry(1,code,wo.Trim(),DateTimeOffset.UtcNow,inputs),Format);
            File.Move(path+".tmp",path);
            File.WriteAllText(Path.Combine(root,code+".draft"),path);
        }
        catch(Exception e)
        {
            Log(e.ToString());
            File.WriteAllText(Path.Combine(root,code+".failed"),"Incomplete Pack and Go");
            throw;
        }
        Log("Saved "+code);
        return new([],folder);
    }
}
