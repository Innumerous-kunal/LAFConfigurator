using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AssemblyTrial;

public partial class Main : Window
{
    readonly Catalog db = new();
    TextBox[] Fields => [W,D,H,Surface,Velocity,Volume,ClassValue];
    [STAThread] public static void MainEntry() => new Application().Run(new Main());
    public Main()
    {
        InitializeComponent();
        Reset(null,null);
        foreach(var field in Fields.Append(WO)) field.TextChanged += (_,_) => ClearResults();
        Refresh(null,null);
    }
    void ClearResults()
    {
        Matches.ItemsSource=null;
        Summary.Text="Run a search from Configuration.";
    }
    void Reset(object sender,RoutedEventArgs args)
    {
        Fill(new(1200,600,600,750,100,800,5));
        ClearResults();
    }
    void Fill(Inputs input)
    {
        WO.Clear();
        foreach(var (field,value) in Fields.Zip(input.Values())) field.Text=value.ToString();
        Tabs.SelectedIndex=0;
        Status.Text=db.Home;
    }
    Inputs Read()
    {
        int[] a=Fields.Select(x=>int.TryParse(x.Text,out int n)?n:0).ToArray();
        Inputs data=new(a[0],a[1],a[2],a[3],a[4],a[5],a[6]);
        data.Validate();
        return data;
    }
    Inventory Inspect()
    {
        var scan=db.Scan();
        History.ItemsSource=scan.Rows;
        Issues.Text=scan.Issues.Count==0 ? "Local records • "+db.Records : string.Join("\n",scan.Issues);
        return scan;
    }
    void Error(Exception ex)
    {
        try { db.Log(ex.ToString()); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        Status.Text="Stopped. See "+Path.Combine(db.Home,"Generation.log");
        MessageBox.Show(this,ex.Message,"Assembly reuse",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    void Refresh(object sender,RoutedEventArgs args)
    {
        try { Inspect(); } catch(Exception e) { Error(e); }
    }
    void LoadInputs(object sender,RoutedEventArgs args)
    {
        if(History.SelectedItem is Item row) Fill(row.Inputs);
        else MessageBox.Show(this,"Select a history row first.");
    }
    void CloseResults(object sender,RoutedEventArgs args) => Tabs.SelectedIndex=0;
    void ShowHits(Item[] hits,bool incomplete=false)
    {
        Matches.ItemsSource=hits;
        Summary.Text=(hits.Length==0 ? "No matching inputs in the readable records." :
            $"{hits.Length} exact input match(es). Generation stopped. Review the assemblies manually for design changes.")
            +(incomplete?" Search incomplete. See Configuration history.":"");
        Tabs.SelectedIndex=1;
        Status.Text=db.Home;
    }
    void Search(object sender,RoutedEventArgs args)
    {
        ClearResults();
        try { var scan=Inspect(); ShowHits(scan.Matches(Read()),scan.Issues.Count>0); }
        catch(Exception e) { Error(e); }
    }
    string Archive()
    {
        var path=Path.Combine(db.Home,Master.Zip);
        if(File.Exists(path)) return path;
        var picker=new OpenFileDialog { Title="Select the original VLAF_Skeleton.zip", Filter="ZIP files|*.zip" };
        if(picker.ShowDialog(this)!=true) throw new OperationCanceledException("Master selection cancelled.");
        File.Copy(picker.FileName,path+".tmp",true);
        using(var f=File.OpenRead(path+".tmp"))
            if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f))!=Master.Digest)
                throw new InvalidDataException("Please select the original VLAF_Skeleton.zip.");
        File.Move(path+".tmp",path);
        return path;
    }
    async void Generate(object sender,RoutedEventArgs args)
    {
        Tabs.IsEnabled=false;
        ClearResults();
        try
        {
            var input=Read();
            var wo=WO.Text.Trim();
            var scan=Inspect();
            var hits=scan.Matches(input);
            if(hits.Length>0) { ShowHits(hits,scan.Issues.Count>0); return; }
            if(scan.Issues.Count>0) throw new InvalidDataException("Generation blocked. See Configuration history.\n"+scan.Issues[0]);
            if(wo.Length==0) throw new InvalidDataException("Enter a work order.");
            var zip=Archive();
            Status.Text="Generating local assembly. Leave SOLIDWORKS idle until complete.";
            var done=new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker=new Thread(()=>
            {
                try { done.SetResult(db.Generate(input,wo,(folder,code)=>new Cad(db.Log).Build(zip,folder,code,input))); }
                catch(Exception e) { done.SetException(e); }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            var result=await done.Task;
            Inspect();
            if(result.Created==null) ShowHits(result.Matches);
            else Status.Text="Saved assembly and drawing in "+result.Created;
        }
        catch(Exception e) { Error(e); }
        finally { Tabs.IsEnabled=true; }
    }
}
static class Startup
{
    [STAThread] public static void Main() => AssemblyTrial.Main.MainEntry();
}
