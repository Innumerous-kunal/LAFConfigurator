# VLAF assembly reuse • PDM trial

This branch runs the existing WPF demo against a SOLIDWORKS PDM Professional vault. Vault operations are read-only. A new design is staged locally, with a provisional VLAF number. The app does not add files, assign production numbers, check out, check in or run Copy Tree.

## Start

1. On Windows x64 install the .NET 10 SDK, SOLIDWORKS and PDM Professional client. Sign into the test vault view. Run **RunDemo.cmd**. For nonstandard installs set SwDir to the SOLIDWORKS folder and PdmInteropDll to the full path of EPDM.Interop.epdm.dll before launching.
2. In **PDM setup** enter the vault name and full local view paths to the JSON and generated assembly folders. Choose dedicated trial folders below the vault root, with read access to all test records. Enter the local skeleton folder. If the skeleton is in PDM, get the latest CAD set in Explorer first.
3. Select **Test connection and save settings**. Confirm the counts and paths in **Configuration history**. Settings under %LOCALAPPDATA%\VLAF-PDM-Trial contain paths and the vault name only. Authentication uses LoginAuto.
4. Select a history row and **Load selected inputs**. Change the work order. **Generate** should return the matching assembly code and path, with candidate counts after each field. No SOLIDWORKS launch on a match. All further design decisions are manual.
5. Change width by 1 mm and select **Search**. If there are no matches, **Generate** rechecks the search before making a local copy. Close all open SOLIDWORKS documents before generating. Confirm the copied models and drawings in SOLIDWORKS. The output path appears in the status line.

## Test data

Use the existing demo's schema 1 JSON format. For a known checked-in test assembly, the JSON filename, Code field and assembly basename must agree, including any leading zeros. For example, the following test record belongs in VLAF-006.json with VLAF-006.SLDASM in the assembly folder or its VLAF-006 subfolder. Use the actual inputs of the test assembly.

```json
{
  "Schema": 1,
  "Code": "VLAF-006",
  "WorkOrder": "WO-101",
  "Created": "2026-12-30T12:00:00Z",
  "Inputs": {
    "Width": 1200, "Depth": 600, "Height": 600, "SurfaceHeight": 750,
    "Velocity": 100, "Volume": 800, "Cleanliness": 5
  }
}
```

## Search and limitations

The app queries visible files recursively, retrieves checked-in JSON versions into temporary folders and removes those copies after reading. It reads the JSONs before filtering. Sequential elimination reduces comparisons, not PDM downloads. Work order and metadata are excluded. Each search starts fresh and stops at zero candidates. A single surviving record must still pass every field.

Locked or missing records, ambiguous assembly names and invalid JSON block generation. The missing-JSON check applies to assemblies directly in the configured folder or in a same-named subfolder. Other nested assemblies can be components. The app cannot detect hidden records or guarantee simultaneous-user uniqueness. It uses filenames and JSON codes, without verifying data-card values, geometry or release state. Review matches manually.

Local drafts are separated by vault and folder pair under Trials. History distinguishes staged rows from PDM assembly versions. A staged record is visible only on this computer. To test cross-machine discovery, a designer must separately register the assembly and corresponding JSON in the trial vault. Do not use the provisional number as a production code.

## CAD assumptions

The PDM setup tab selects the source location. The trial opens VLAF_Skeleton.SLDASM normally and runs Pack and Go with VLAF_Skeleton.SLDDRW included. It closes the master without saving and applies equation changes to the generated copy. The trial does not use VLAF500.SLDDRW. Component basenames are retained to preserve equation references. Keep unrelated documents closed throughout generation and inspect one generated set at a time.

Expected assembly globals are workingwidth, workingdepth, workingheight, workingsurfaceheight (mm), airflowvelocity (FPM), airflowvolume (CFM), aircleanlinessclass (unitless). The last three use numeric values in the model's conventions. This trial assumes all seven are editable and independent. The app logs detected globals, stops on missing names or unresolved dependencies and checks equation text after reopening. Validate the mapping and drawing on the first Windows run. The trial does not perform full engineering range checks.

## Automated checks

From this folder run `dotnet run --project Tests` for the catalog checks or `dotnet run --project Tests -- "D:\Projects\LAF\CAD\Skeleton files"` to check the two source files as well. Tests use disposable catalog records, a simulated vault and a simulated CAD callback. They do not launch SOLIDWORKS.
