# VLAF assembly reuse trial

Run this standalone WPF project on Windows x64 with the .NET 10 SDK and SOLIDWORKS installed. It leaves the main configurator and PDM workflow separate.

1. Close open SOLIDWORKS documents. Keep VLAF_Skeleton.SLDASM and VLAF_Skeleton.SLDDRW in D:\Projects\LAF\CAD\Skeleton files. Referenced models may be in other accessible folders. Pack and Go copies them into the output. Missing sources and conflicting filenames block the copy. Generated models and drawings must resolve all references within the output folder. CAD binaries are excluded from Git.
2. Double-click **RunDemo.cmd**. For a custom installation, set the SwDir environment variable to the folder containing SolidWorks.Interop.sldworks.dll and SolidWorks.Interop.swconst.dll before launching.
3. Enter WO-101, keep the sample values and click **Generate**. On a new configuration the app checks the skeleton folder automatically. Trial output stays under %LOCALAPPDATA%\VLAF-Assembly-Reuse.
4. After a successful build, enter WO-102 with the same inputs. **Generate** must show VLAF-001 and stop. Review or copy manually outside the configurator. **Close** returns to the form.
5. Change width by 1 mm. **Search** should find no record for the new values on a fresh trial. **Generate** should make a separate assembly. Inspect both assemblies and drawings, including their references and resulting dimensions, in SOLIDWORKS.
6. **Configuration history** loads the selected inputs and clears the work order. Loading never creates a design.

## Matching and files

Only version 1 records written in this trial's format are supported. Seven positive whole-number values are compared by value. Work order, code, date, file paths and JSON property order have no effect. Search reads local JSON and checks file presence without starting SOLIDWORKS. It does not establish physical identity, approved status, revision or engineering validity. Manual copies do not automatically get records. No RKEY, SQL server, PDM writes, automatic replacement or Copy Tree.

In the local trial folder, Configurations holds one JSON per assembly, Generated holds separate code folders, and Generation.log records stages and errors. Missing files, unsupported JSON and orphaned output folders block generation. A failed run may leave a folder marked FAILED.txt for diagnostics without a published record. Correct the problem before retrying. Never use trial codes as production identifiers.

## CAD assumptions

Master.Folder in Master.cs sets the source location. The trial opens VLAF_Skeleton.SLDASM normally and runs Pack and Go with VLAF_Skeleton.SLDDRW included. It closes the master without saving and applies equation changes to the generated copy. The trial does not use VLAF500.SLDDRW. Component basenames are retained to preserve equation references. Keep unrelated documents closed throughout generation and inspect one generated set at a time.

Expected assembly globals are workingwidth, workingdepth, workingheight, workingsurfaceheight (mm), airflowvelocity (FPM), airflowvolume (CFM), aircleanlinessclass (unitless). The last three use numeric values in the model's conventions. This trial assumes all seven are editable and independent. The app logs detected globals, stops on missing names or unresolved dependencies and checks equation text after reopening. Validate the mapping and drawing on the first Windows run. The trial does not perform full engineering range checks.

## Automated checks

From this folder run `dotnet run --project Tests` for the catalog checks or `dotnet run --project Tests -- "D:\Projects\LAF\CAD\Skeleton files"` to check the two source files as well. Tests use disposable catalog records and a simulated CAD callback. They do not launch SOLIDWORKS.
