# Academic diagram sources

These diagram sources accompany the Council 1.1 reports. The frozen Windows candidate is `768fbe8261e0ed67e0a9fa2d3c06bc067754c0ed`. Earlier figures retain their recorded design or implementation baselines, including `85e420d3`. The [Diagram Register](Diagram_Register.xlsx) records source attribution, generated exports and review status. The Test Report and Unit Test snapshots are in [docs/testing](../testing).

| Source | Reproduction | Export evidence |
| --- | --- | --- |
| `.puml` | PlantUML 1.2026.10 on Java 21. Use `java -jar plantuml.jar -charset UTF-8 -tpng FILE.puml` and `-tsvg` for SVG. | The exports dated 2026-12-03 match the embedded images recorded in the Diagram Register. |
| `SDD_Figure_*.dot` | Graphviz. Use `dot -Gdpi=220 -Tpng FILE.dot -o FILE.png` and `-Tsvg` for SVG. Use `neato -n2` in place of `dot` for Match Initialization and Result Reward. | The Phase 2 archive dated 2026-12-02 retains the matched PNG and SVG exports. Use the original font and Graphviz renderer to reproduce bytes. The earlier independent renderer recorded in the review was Graphviz 2.42.4. |
| `.drawio` | Open the editable master in diagrams.net and export the page identified in the Diagram Register. The recovered R1 and SDD pages retain their original page IDs. | Some historical figures have no recorded renderer version or exact native re-export. |
| `Report3/R3_StateMachine_19_AED_Effect.drawio` | Run `python Report3/render_aed.py OUTPUT_DIR` from this directory with Python 3.12, Pillow 13.0.0 and Windows Arial and Arial Bold. | Reproduced the 2026-12-03 PNGs and SVGs for Figures 19(a–c) byte for byte. |
| `RC_Figure_01_Evaluation_Design.mmd` | Open the original Mermaid flowchart and render with a Mermaid renderer. | The stored PNG matches the Research report. The original Mermaid renderer version was unrecorded. |
| `GDD/GDD_Figure_*.dot` | Run `dot -Tsvg FILE.dot -o FILE.svg` with Graphviz 2.44.1 and Arial. | The five sources were reconstructed from the GDD on 2026-12-04. The Diagram Register links the corresponding SVGs and identifies the earlier embedded PNGs. |

The original source of SDD Figure 4 was unavailable at correction time. Its PlantUML file is the reconstructed replacement. The SDD class and authentication panels are the corrected sources for the current report. `R4_Recovered_Embedded_Pages.drawio` and `Shared/R1_Core_Gameplay_Loop.drawio` contain selected original pages from the editable XML embedded in the Report 1 gameplay-loop PNG.

Report 4 Figure 2 distinguishes Windows 768fbe82 from the recorded production Backend and Web revisions. The current [SVG](SDD_Figure_01b_Deployment.svg) was exported from [the DOT master](SDD_Figure_01b_Deployment.dot) with Graphviz 2.44.1. The [PNG embedded in the report](SDD_Figure_01b_Deployment.png) was rasterized from a Chrome PDF render of that SVG. The Phase 2 archive retains the historical export.

Report 4 Figures 9 and 14 each use six [A4 panels](SDD_Sequence_Panels/) embedded at 184 mm. Open the `Figure 9a–9f` and `Figure 14a–14f` pages in the [same draw.io master](R4_Recovered_Embedded_Pages.drawio). The full recovered interactions remain on `SDD-03B` and `SDD07B`. The Diagram Register lists panel IDs, report pages and checksums. To regenerate a print panel with draw.io Desktop 32.8.0, run `draw.io.exe --export --page-index N --format png --scale 2.7 --output OUTPUT.png R4_Recovered_Embedded_Pages.drawio`, where N is 7–12 for Figure 9 or 13–18 for Figure 14.

The residual check exported every active master: 23 draw.io files with 71 logical pages, 17 Graphviz DOT files including both fixed-layout `neato -n2` files, six PlantUML files, and one Mermaid file. It used draw.io Desktop 32.8.0, Graphviz 16.1.0 and PlantUML on Java 21. This establishes that the sources render with the documented tools. Historical exports can differ in bytes if the renderer version or installed fonts differ.

The selected table and foreign-key registers describe the historical Phase 2 scope. The current schema source is the Backend model and migrations. The implementation annex is [Traceability-Delta.csv](../Traceability-Delta.csv). A source path or an export hash alone does not establish human PR review, release qualification or formal acceptance.
