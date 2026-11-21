# Pachyderm desktop tools

Open `Pachyderm_Desktop.sln` and choose either startup project. The two applications use the adjacent Universal and Noise Control source projects from the DEV checkout. The projects target .NET 7 and select Eto's WPF backend on Windows, MonoMac on macOS, and GTK on Linux. Rhino is not required. Build on the target OS with `dotnet build Pachyderm_Desktop.sln -p:UseRhinoEto=false`. Install the x64 .NET 7 Desktop Runtime for Windows. Linux needs GTK 3 and the .NET 7 runtime. On macOS build the app bundle with `dotnet build Pachyderm_Desktop.sln -r osx-arm64 --self-contained false -p:UseRhinoEto=false` (use `osx-x64` for Intel). Use the .NET 7 runtime matching the app architecture.

For compilation checks from another OS, add `-p:DesktopPlatform=Linux` or `-p:DesktopPlatform=macOS -p:MacBuildBundle=false`. This checks managed compilation and backend references. Build on macOS to create and check the app bundle. On Linux and macOS, FFT-based operations require system FFTW double- and single-precision libraries. The app loads the platform's native FFTW libraries when those operations need them.


**AbsorptionDesigner** opens the existing materials designer. Choose a material assignment to save its layer buildup and finite-sample settings as JSON. Pass a saved JSON file as the first command-line argument to reopen it. The designer uses the Universal library's existing material catalog and its usual catalog refresh behavior.

**NoiseControl** opens with an editable example. Select a node on the **Duct diagram** or a row on **Components** to edit its properties. Right-click blank canvas space to add a fan or source. Select a component and use **Add component**, or right-click an outlet. If that outlet already feeds another component, the new fitting is inserted before it and the downstream run stays connected. Click a specific outlet when inserting after a junction. An inserted junction keeps the existing run on its first outlet. Add terminals at the end of a run. A junction exposes one outlet per entry in **Branches**. To reconnect an existing component, click the upstream outlet and then its inlet. Drag cards to arrange them, or use **Arrange diagram**. The model recalculates as you edit. Each node table shows component loss and resulting octave-band sound power, rounded to whole decibels. Use **Node power** to switch between total, equipment, aerodynamic, and breakout power. Junctions show a pair of rows per outlet. The loss row shows through-duct attenuation, or end reflection at a terminal. Breakout sums the radiated power of the segments belonging to each component. A dash indicates unavailable or inapplicable data. Use **Save** and **Open** to keep worksheets, and **Export CSV** to capture results. Spectra run from 63 Hz through 8 kHz. The plan and elevation use the model's wall, lining and junction wires.

- Upstream ports are written as `row.port`, for example `3.2` for the second port of row 3. A port accepts one downstream component. Insert a junction to split it.
- Dimensions are inches, run lengths are feet, flow is CFM, pressure is inches water gauge, and explicit coordinates are metres. A source starts facing world +X. Bend yaw and pitch are relative to its inlet frame.
- A junction's **Branches** property contains one `width,height,CFM,yaw,pitch,radius` group per port, separated by semicolons. Use zero height for round ports and zero flow for the library's area-based allocation. Optional hub and port coordinates use the model's placement validation.
- Use **Outlet** to calculate terminal sound power with free-end or flush reflection and optional diffuser NC. The status line reports calculation issues. Hover over it for catalog details and warnings, including unavailable junction pressure-loss results. The reported pressure totals omit those fittings.
- Use **InsertionLoss** for a silencer with known eight-band insertion loss, optional downstream regenerated sound power, and pressure drop. **Vav** uses the existing bundled catalog for supported supply-air selections.


## Use Noise Control from an MCP client

1. Open a worksheet and choose **Tools → Connect an AI (MCP)**. Note the process ID.
2. Configure a local **stdio** server in your MCP client. Use the built `NoiseControl` executable and pass `--mcp-stdio` and the process ID as two arguments. You can also run the DLL with `dotnet`.
3. Keep the worksheet window open. After restarting the app, start MCP again and update the configured process ID. Choose **Tools → Stop MCP server** to disconnect the client.

Example client configuration using the DLL form:

```json
{
  "mcpServers": {
    "pachyderm-noise-control": {
      "command": "dotnet",
      "args": ["/absolute/path/to/NoiseControl.dll", "--mcp-stdio", "12345"]
    }
  }
}
```

The connection stays on the machine under the same user account and accepts one client at a time. Edits affect the active worksheet in memory. Use **File → Save** to save the result.

- `noise_control_components` lists all supported components, editable fields, defaults, units and outlet counts. Pass a `kind` such as `"Junction"` for one component.
- `noise_control_worksheet` returns the open worksheet, its connections and its revision.
- `noise_control_apply` takes that revision and a batch of `upserts` and/or `removeIds`. An upsert uses a stable positive `Id`; a new component also needs a `Kind`. Existing components keep omitted fields. To insert along a run, update the old downstream component's `Upstream` in the same batch. Use `replace: true` to build a new worksheet or `dryRun: true` to calculate a candidate before applying.
- `noise_control_calculate` returns octave-band power, attenuation, flow and warnings. Unavailable or non-finite values appear as JSON null. Room cards are editable through their nested `Room` settings. Run room ray tracing from the desktop app.

For plan-based work, attach the PDF or image to an AI client that can read drawings. The client interprets the drawing and sends component and connection data to Noise Control. Pachyderm validates and calculates the resulting network.

> Read the supply plan and model AHU-1 through its tagged terminals in the open Noise Control worksheet. Use the duct sizes, lengths and CFM shown on the plan. Ask me about missing inputs. Dry-run the network and show me the proposed components, assumptions and calculation warnings before applying it.

## GPU model viewport

The Noise Control 3D tab uses Eto.Veldrid with persistent GPU buffers for duct wires, shaded room faces, outlines and room labels. Orbit, pan and zoom update the camera. Model and color changes upload the corresponding scene buffers. Fit resets pan and zoom. Labels are rasterized at the window's pixel scale and uploaded when the scene labels change.

Windows uses Direct3D 11, macOS uses Metal, and Linux uses the GTK/OpenGL handler (OpenGL 3.3 or later). The Mac64 handler matches the existing Eto Mac64 backend. The shader compiler package includes a universal x64/arm64 Mac library. Windows rendering and controls have been exercised in the running app. Linux and macOS have compilation checks, with native rendering still requiring verification on those platforms, including the Linux display-server setup.

GPU notices are copied into the ThirdParty folder beside the application. The inherited WPF toolkit license issue is described there and requires resolution for a GPLv3-compatible Windows distribution.

## Acoustic plenums

Right-click an upstream outlet (in the diagram or 3D view) and choose **Acoustic plenum**. The outlet size is in inches, with height zero for round; the clear chamber dimensions and offsets are in feet. The card inherits the upstream section and duct lining. The acoustic calculation deducts that duct lining from its opening sizes, while the chamber dimensions are already clear dimensions.

The editor provides end/left/right/up/down outlets, end offsets or side-wall offsets, independent low-frequency wall-construction and surface-absorption choices, lining coverage and other-surface material, optional custom average absorption, inlet directivity, and sound speed. Low-frequency wall data describe a construction and are not inferred just from a surface absorption coefficient. Calculation warnings report the handbook validity envelope. The 3D view shows a chamber body and the downstream duct starts at the selected outlet face.

The method follows ASHRAE 2023 HVAC Applications Chapter 49, equations 4-8 and tables 12-15. Pressure loss is user supplied; plenum self-noise and shell breakout are not predicted. The user's conservative 8 kHz extension follows a falling 2-4 kHz attenuation trend, otherwise holding the 4 kHz value, with a zero lower bound. This is explicitly an engineering extrapolation beyond ASHRAE's 5 kHz method limit. Custom absorption uses seven coefficients through 4 kHz; an eighth coefficient is accepted by the library but unused.

The card participates in automatic calculation, downstream endpoint plots, MCP editing, JSON save/open, the Grasshopper worksheet export, and spreadsheet exports through the shared network calculation.
