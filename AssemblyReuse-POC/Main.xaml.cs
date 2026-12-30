using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AssemblyTrial;

public partial class Main : Window
{
    readonly Catalog app = new();
    Catalog db;
    TextBox[] Fields => [W,D,H,Surface,Velocity,Volume,ClassValue];
    [STAThread] public static void MainEntry() => new Application().Run(new Main());
    public Main()
    {
        InitializeComponent();
        db=app;
        VaultSettings profile;
        try { profile=VaultSettings.Load(app.Home) ?? throw new InvalidDataException("Empty settings"); }
        catch(Exception e) { Error(e); profile=VaultSettings.Default; }
        VaultName.Text=profile.Name;
        JsonRoot.Text=profile.JsonFolder;
        AssemblyRoot.Text=profile.Assemblies;
        SkeletonRoot.Text=profile.Skeleton;
        SourcePath.Text=profile.Skeleton;
        Reset(null,null);
        foreach(var field in Fields.Append(WO)) field.TextChanged += (_,_) => ClearResults();
        foreach(var field in new[]{VaultName,JsonRoot,AssemblyRoot,SkeletonRoot})
            field.TextChanged+=(_,_)=>{ ClearResults(); History.ItemsSource=null; Issues.Clear(); Connection.Text=""; SourcePath.Text=SkeletonRoot.Text; };
        if(string.IsNullOrWhiteSpace(VaultName.Text)) Tabs.SelectedIndex=3;
    }
    void ClearResults()
    {
        Trace.Text="";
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
    VaultSettings Settings() => new(VaultName.Text.Trim(),JsonRoot.Text.Trim(),AssemblyRoot.Text.Trim(),SkeletonRoot.Text.Trim());
    Inventory Scan(VaultSettings settings)
    {
        var reader=new PdmReader(settings.Name);
        return new VaultSearch(reader).Scan(settings,new([],[]),db);
    }
    static Task<T> RunSta<T>(Func<T> action)
    {
        var done=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try { done.SetResult(action()); }
            catch(Exception e) { done.SetException(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
    void Display(Inventory scan,VaultSettings settings)
    {
        History.ItemsSource=scan.Rows;
        Issues.Text=scan.Issues.Count==0 ? "JSON folder • "+db.Records : string.Join("\n",scan.Issues);
        Connection.Text=Status.Text=$"{settings.Name}   |   {scan.Rows.Count} records including local drafts   |   {scan.Issues.Count} issues";
    }
    void Error(Exception ex)
    {
        try { db.Log(ex.ToString()); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        Status.Text="Stopped. See "+Path.Combine(db.Home,"Generation.log");
        MessageBox.Show(this,ex.Message,"Assembly reuse",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    async void Refresh(object sender,RoutedEventArgs args) => await Execute(false,false);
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
    }
    async void Search(object sender,RoutedEventArgs args) => await Execute(true,false);
    async void Generate(object sender,RoutedEventArgs args) => await Execute(true,true);

    async Task Execute(bool search,bool generate)
    {
        Tabs.IsEnabled=false;
        ClearResults();
        History.ItemsSource=null;
        Issues.Clear();
        Connection.Text="";
        try
        {
            var settings=Settings();
            settings.Validate();
            db=new Catalog(settings.Stage(app.Home),settings);
            var input=search ? Read() : null;
            var wo=WO.Text.Trim();
            Status.Text="Searching PDM and local drafts…";
            var scan=await RunSta(()=>Scan(settings));
            settings.Save(app.Home);
            Display(scan,settings);
            if(!search) return;
            var steps=new List<string>{"Start "+scan.Rows.Count};
            var hits=scan.Matches(input,steps.Add);
            Trace.Text=string.Join("  →  ",steps);
            db.Log(settings.Name+" | "+Trace.Text);
            if(!generate || hits.Length>0 || scan.Issues.Count>0)
            {
                ShowHits(hits,scan.Issues.Count>0);
                return;
            }
            if(wo.Length==0) throw new InvalidDataException("Enter a work order.");
            var source=Master.Validate(settings.Skeleton);
            Status.Text="Rechecking PDM before Pack and Go. Leave SOLIDWORKS idle.";
            var result=await RunSta(()=>db.Generate(input,wo,
                (folder,code)=>new Cad(db.Log).Build(source,folder,code),()=>Scan(settings)));
            if(result.Created==null) { Trace.Text="Match found during final check."; ShowHits(result.Matches); }
            else
            {
                Status.Text="Pack and Go complete. Review and check in manually. "+result.Created+" • JSON "+Path.Combine(db.Records,Path.GetFileName(result.Created)+".json");
                History.ItemsSource=null;
                Issues.Text="Refresh to include the new draft.";
            }
        }
        catch(Exception e) { Error(e); }
        finally { Tabs.IsEnabled=true; }
    }
}
static class Startup
{
    [STAThread] public static void Main() => AssemblyTrial.Main.MainEntry();
}
