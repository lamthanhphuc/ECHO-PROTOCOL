# Academic diagram sources

These diagram sources accompany the Council 1.1 reports. The frozen Windows candidate is `768fbe8261e0ed67e0a9fa2d3c06bc067754c0ed`. Earlier figures retain their recorded design or implementation baselines, including `85e420d3`. The [Diagram Register](Diagram_Register.xlsx) records source attribution, generated exports and review status. The Test Report and Unit Test snapshots are in [docs/testing](../testing).

| Source | Reproduction | Export evidence |
| --- | --- | --- |
| `.puml` | PlantUML 1.2026.10 on Java 21. Use `java -jar plantuml.jar -charset UTF-8 -tpng FILE.puml` and `-tsvg` for SVG. | The Diagram Register records the matching embedded images. |
| `SDD_Figure_*.dot` | Graphviz. Use `dot -Gdpi=220 -Tpng FILE.dot -o FILE.png` and `-Tsvg` for SVG. Use `neato -n2` in place of `dot` for Match Initialization and Result Reward. | The Phase 2 archive dated 2026-12-02 retains the matched PNG and SVG exports. Use the original font and Graphviz renderer to reproduce bytes. The earlier independent renderer recorded in the review was Graphviz 2.42.4. |
| `.drawio` | Open the editable master in diagrams.net Desktop 32.8.0. The current page opens first in each verified master. Use its page ID in the Diagram Register to identify the matching figure. | Historical pages retain their original IDs and relative order. |
| `Report3/R3_StateMachine_19_AED_Effect.drawio` | Run `python Report3/render_aed.py OUTPUT_DIR` from this directory with Python 3.12, Pillow 13.0.0 and Windows Arial and Arial Bold. | Reproduced the 2026-12-03 PNGs and SVGs for Figures 19(a–c) byte for byte. |
| `RC_Figure_01_Evaluation_Design.mmd` | Open the original Mermaid flowchart and render with a Mermaid renderer. | The Mermaid source defines the flow. Use the [editable SVG](RC_Figure_01_Evaluation_Design.svg) to reproduce the approved layout with a browser renderer. |
| [GDD editable sources](GDD/render_gdd_diagrams.py) | With Python 3.12, ReportLab 4.4.9, Arial and Poppler 26.11.0, run `python docs/diagrams/GDD/render_gdd_diagrams.py` from the repository root. Append a figure number to render only that figure. | Figures 1, 4, 8, 16 and 17. The Diagram Register links each source function and records the embedded PNG SHA-256. |
| `GDD/GDD_Figure_*.dot` | Graphviz 2.44.1 and Arial. | Historical reconstructions from 04 Dec 2026. |

## Report 4

The [deployment view](SDD_Figure_01b_Deployment.dot) uses fixed positions for the UML nodes and connectors. Use Graphviz 16.1.0 with Arial and run `neato -n2 -Tsvg FILE.dot -o FILE.svg` or `neato -n2 -Gdpi=240 -Tpng FILE.dot -o FILE.png`.

The [component view](SDD_Figure_01a_Component.dot) uses fixed positions. To reproduce it with Graphviz 16.1.2, run `neato -n2 -Tsvg FILE.dot -o FILE.svg` or `neato -n2 -Gdpi=200 -Tpng FILE.dot -o FILE.png`. For the [conceptual ERD](R4_Figure_04_Conceptual_ERD.dot), use Graphviz 16.1.0 with Arial and `neato -n2`. Use 240 dpi when exporting PNG. The earlier PlantUML conceptual source remains in the repository. For the six logical ERDs (Figures 4-9), use Graphviz 16.1.0 and Arial with `neato -n2`. Export with `-Tsvg` for SVG or `-Gdpi=240 -Tpng` for PNG. The views use Crow's Foot symbols and display selected PostgreSQL columns.

The logical ERDs cover 36 tables and 45 foreign keys. The [physical schema for §2.3](Report4/Physical_Schema.md) lists all 50 application tables and the two MongoDB collections. To regenerate it from the pinned Backend source, run `python docs/diagrams/Report4/generate_physical_schema.py` from the repository root.

Use the PlantUML masters for the gameplay and backend class views (Figures 10–11) and the five sequences for [session authority](R4_Sequence_Session.puml), [result settlement](R4_Sequence_ResultReward.puml), [economy](R4_Sequence_Economy.puml), [Remote Fixed](R4_Sequence_Fixed.puml), and [AED](R4_Sequence_AED.puml) (Figures 12–15 and 17). Figure 16 uses the updated Salvage flowchart on page `R4-ALG01` of [the recovered draw.io master](R4_Recovered_Embedded_Pages.drawio). To compare a native render with the approved image, use draw.io Desktop 32.8.0 with `--page-index 1 --format png --scale 2 --border 12`.

The recovered draw.io master retains `SDD-03B` and `SDD07B` and their historical [six-panel exports](SDD_Sequence_Panels/). The historical print panels use page indices 7–12 and 13–18 at scale 2.7. The [historical Phase 2 Drive archive](https://drive.google.com/file/d/1O4TfvhlRayVec5lgkprgTHGz7bWmg_up/view) records its figure set in `Active_Report4_Diagrams.tsv`. Use the Diagram Register for current source links. The existing [design traceability CSV](../Traceability-Delta.csv) supplies detailed source locators.

Use the editable fixed-layout SVGs linked in the register for the approved placement and routing in SDD Figures 10 and 11. PlantUML regenerates the class model, including all three Figure 11 panels. For the tall Figure 14 PNG, set `PLANTUML_LIMIT_SIZE=8192` before running PlantUML.

Historical exports can differ in bytes depending on the renderer and installed fonts. The Diagram Register records the active report placements and the exact embedded PNG hashes.
