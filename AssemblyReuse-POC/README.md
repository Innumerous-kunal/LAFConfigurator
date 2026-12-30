# VLAF input matching with a PDM assembly • Pack and Go trial

Use **RunDemo.cmd** on Windows x64 with the .NET 10 SDK, SOLIDWORKS and the PDM Professional client. For custom installations set SwDir to the SOLIDWORKS program folder and PdmInteropDll to the full EPDM.Interop.epdm.dll path.

The prefilled profile uses INNUMAEOURS. Under the WASHING MACHINE Output Folder the master is WO-99 / changeparts / 10ml (sr1) / 201019100022622.SLDASM. A successful run creates these files in the local vault view.

- Output Folder / VLAF-POC-xxxxxxxxxxxx / VLAF-POC-xxxxxxxxxxxx.SLDASM and packaged components
- Output Folder / 01-WO Database / WO Configuration loader / VLAF-POC-xxxxxxxxxxxx.json

The suffix is a random trial identifier, independent of the input values. The software does not consume a PDM serial number. The copy represents the supplied washing-machine model. The seven VLAF engineering values are stored in JSON only. The program does not set equations, save changes to models or require a drawing.

## Try it

1. Sign in to the PDM view. Get Latest Version of the master with its references in Explorer. Close all SOLIDWORKS documents.
2. Launch the demo. On PDM setup check the prefilled paths and select **Test connection and save settings**. This checks access to the two search folders. It does not open CAD files or test write permissions.
3. Enter WO-101 and click **Generate**. Any match stops the workflow. Otherwise the demo repeats the search, runs Pack and Go with the new top-level name, verifies copied references and writes a new JSON after success. Component names stay unchanged. Conflicting component filenames block packaging.
4. Enter WO-102 without changing the seven values. The previous code should appear with no new copy. Change width by 1 mm for a different input set. Only the stored input values change between designs. The copied geometry stays the same.
5. Review and add/check in the new files manually according to vault policy for cross-machine visibility. The demo itself does not call PDM Add or Check In. Check for duplicate component filenames before adding any copied parts. PDM may restrict duplicate filenames.

## Search scope

Only VLAF-POC- prefixed trial JSONs and matching assembly names are searched. Existing washing-machine JSONs, assemblies and work order numbers are not used for matching. PDM discovery reads accessible checked-in JSON versions and resolves their codes against assembly filenames. Local draft markers in %LOCALAPPDATA%\\VLAF-PDM-Trial identify trials created on this PC before publication. Once published, the PDM record takes precedence. Avoid partially publishing a pair. Checked-out, missing, ambiguous or invalid records can block generation. The trial does not validate approval state or guarantee vault-wide visibility.

Each search starts with a new candidate list. Filtering stops at zero, and a surviving record must match all seven fields. Only JSON retrieval and file metadata are needed for search. Review the assemblies manually after a match.

Run **dotnet run --project Tests** from this folder to run simulated vault and filesystem checks. Live CAD and PDM integration require Windows and the actual client libraries.
