using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

record Inputs(int Width, int Depth, int Height, int SurfaceHeight, int Velocity, int Volume, int Cleanliness)
{
    public int[] Values() => [Width, Depth, Height, SurfaceHeight, Velocity, Volume, Cleanliness];
    public void Validate()
    {
        if (Values().Any(n => n <= 0)) throw new InvalidDataException("Enter positive whole numbers for all seven inputs.");
    }
}

record Entry(int Schema, string Code, string WorkOrder, DateTimeOffset Created, Inputs Inputs);
record Item(Entry Record, string Assembly)
{
    public string Code => Record.Code;
    public string WorkOrder => Record.WorkOrder;
    public Inputs Inputs => Record.Inputs;
    public string Date => Record.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
record Inventory(List<Item> Rows, List<string> Issues)
{
    public Item[] Matches(Inputs values) => Rows.Where(row => row.Inputs == values).ToArray();
}
record Outcome(Item[] Matches, string Created);

class Catalog(string root)
{
    static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false
    };
    public string Generated => Path.Combine(root, "Generated");
    public string Records => Path.Combine(root, "Configurations");
    public Catalog() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VLAF-Assembly-Reuse")) {}
    public string Home => root;
    public void Log(string message)
    {
        Directory.CreateDirectory(root);
        File.AppendAllText(Path.Combine(root,"Generation.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
    }
    public Inventory Scan()
    {
        Directory.CreateDirectory(Generated);
        Directory.CreateDirectory(Records);
        Inventory result = new([], []);
        foreach (var path in Directory.EnumerateFiles(Records, "*.json").OrderDescending())
        {
            try
            {
                var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(path), Format);
                if (entry?.Schema != 1 || entry.Inputs == null || string.IsNullOrWhiteSpace(entry.WorkOrder) ||
                    entry.Created == default || entry.Code == null || !Regex.IsMatch(entry.Code, @"\AVLAF-[0-9]{3,9}\z") ||
                    entry.Code != Path.GetFileNameWithoutExtension(path))
                    throw new InvalidDataException("Invalid schema, metadata or assembly code.");
                entry.Inputs.Validate();
                var stem = Path.Combine(Generated, entry.Code, entry.Code);
                foreach (var ext in new[]{".SLDASM",".SLDDRW"})
                    if (!File.Exists(stem+ext) || new FileInfo(stem+ext).Length == 0)
                        throw new InvalidDataException("Missing or empty " + stem + ext);
                result.Rows.Add(new(entry, stem + ".SLDASM"));
            }
            catch (Exception e) { result.Issues.Add(Path.GetFileName(path)+" — "+e.Message); }
        }
        foreach (var dir in Directory.EnumerateDirectories(Generated,"VLAF-*"))
            if (!File.Exists(Path.Combine(Records, Path.GetFileName(dir)+".json")) && !File.Exists(Path.Combine(dir,"FAILED.txt")))
                result.Issues.Add("Unrecorded assembly folder " + dir);
        return result;
    }

    public Outcome Generate(Inputs inputs, string wo, Action<string,string> build)
    {
        inputs.Validate();
        if (string.IsNullOrWhiteSpace(wo)) throw new InvalidDataException("Enter the work order number.");
        Directory.CreateDirectory(root);
        using var guard = File.Open(Path.Combine(root,"generation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var inventory = Scan();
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
            code = $"VLAF-{number++:D3}";
            folder = Path.Combine(Generated, code);
        } while (Directory.Exists(folder) || File.Exists(folder));
        Log($"Building {code} for {wo}: {inputs}");
        Directory.CreateDirectory(folder);
        try
        {
            build(folder,code);
            foreach (var ext in new[]{".SLDASM",".SLDDRW"})
                if (new FileInfo(Path.Combine(folder,code+ext)).Length == 0) throw new IOException("Empty output "+ext);
            var path = Path.Combine(Records,code+".json");
            File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(new Entry(1,code,wo.Trim(),DateTimeOffset.UtcNow,inputs),Format));
            File.Move(path+".tmp",path);
        }
        catch(Exception e)
        {
            File.WriteAllText(Path.Combine(folder,"FAILED.txt"),e.ToString());
            throw;
        }
        Log("Saved "+code);
        return new([],folder);
    }
}
