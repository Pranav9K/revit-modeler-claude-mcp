from docx import Document
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.shared import Inches, Pt, RGBColor
from docx.oxml import OxmlElement
from docx.oxml.ns import qn


OUTPUT = r"C:\Users\Pranav\Files\Code\revit-mcp\reports\Internship_Project_Report_Days_1-3.docx"

doc = Document()
section = doc.sections[0]
section.page_width = Inches(8.5)
section.page_height = Inches(11)
section.top_margin = section.bottom_margin = Inches(0.9)
section.left_margin = section.right_margin = Inches(0.95)

for name in ("Normal", "Title", "Subtitle", "Heading 1", "Heading 2", "List Bullet"):
    style = doc.styles[name]
    style.font.name = "Times New Roman"
    style.font.color.rgb = RGBColor(0, 0, 0)
    for run_props in style.element.xpath("./w:rPr"):
        for font in run_props.xpath("./w:rFonts"):
            font.set(qn("w:ascii"), "Times New Roman")
            font.set(qn("w:hAnsi"), "Times New Roman")
            font.set(qn("w:eastAsia"), "Times New Roman")

doc.styles["Normal"].font.size = Pt(11)
doc.styles["Normal"].paragraph_format.space_after = Pt(5)
doc.styles["Normal"].paragraph_format.line_spacing = 1.08
doc.styles["Title"].font.size = Pt(18)
doc.styles["Title"].font.bold = True
doc.styles["Title"].paragraph_format.space_after = Pt(8)
for border in doc.styles["Title"].element.xpath("./w:pPr/w:pBdr/w:bottom"):
    border.set(qn("w:val"), "nil")
doc.styles["Subtitle"].font.size = Pt(10)
doc.styles["Subtitle"].paragraph_format.space_after = Pt(14)
doc.styles["Heading 1"].font.size = Pt(14)
doc.styles["Heading 1"].font.bold = True
doc.styles["Heading 1"].paragraph_format.space_before = Pt(13)
doc.styles["Heading 1"].paragraph_format.space_after = Pt(5)
doc.styles["Heading 1"].paragraph_format.keep_with_next = True
doc.styles["Heading 2"].font.size = Pt(11)
doc.styles["Heading 2"].font.bold = True
doc.styles["Heading 2"].paragraph_format.space_before = Pt(8)
doc.styles["Heading 2"].paragraph_format.space_after = Pt(3)
doc.styles["Heading 2"].paragraph_format.keep_with_next = True
doc.styles["List Bullet"].font.size = Pt(11)
doc.styles["List Bullet"].paragraph_format.space_after = Pt(3)


def para(text="", style=None):
    return doc.add_paragraph(text, style)


def heading(text, level=1):
    return doc.add_heading(text, level)


def bullet(label, text):
    p = doc.add_paragraph(style="List Bullet")
    p.paragraph_format.keep_together = True
    p.add_run(label + " ").bold = True
    p.add_run(text)
    return p


doc.add_paragraph("Revit Modeler: Internship Project Report", "Title")
doc.add_paragraph("Days 1–3, 7–9 December 2026 (Dubai time). Day 4 excluded.", "Subtitle")

heading("Final project objective")
para("Develop a practical AI assistant for Autodesk Revit 2024 that lets an engineer inspect and modify a building information model using natural-language instructions. The assistant should expose model operations through the Model Context Protocol (MCP), validate requests, execute changes through the Revit API, and return useful results to the user. The intended desktop clients are Claude Desktop and Codex, with a Gemini model available through Google Antigravity. The system should be installable on another compatible Windows PC and support architectural and MEP workflows, including modeling, dimensions, materials, linked-model queries, and annotations.")

heading("Technical approach")
para("A desktop AI client chooses an MCP tool. The Python server validates the request and sends it through a local Windows named pipe. A C# add-in running inside Revit performs the Revit API operation in the appropriate Revit context and returns the result. The add-in uses transactions for model edits, so failed operations can be rolled back. By the end of Day 2, all 49 then-current tools used this single add-in; an earlier design forwarded 24 tools to a separate HTTP bridge.")

heading("Day 1 — 7 December 2026")
heading("Building the modeling bridge", 2)
bullet("Starting need.", "The existing Revit connection was mainly read-only. The project goal became allowing an AI client to create and reshape model elements, not only inspect them.")
bullet("Core integration.", "A Revit 2024 C# modeler add-in and MCP bridge were prepared for native walls, rooms and simple sculpted solids. The add-in was built and installed locally, and the client was changed from Claude Code to Gemini through Antigravity when Claude Code access was unavailable.")
bullet("Tool expansion.", "The reported tool set grew from 29 to 47 tools: 24 commands from the existing Revit MCP bridge and 23 modeling tools in the new add-in. Added functions covered view activation, wall and reference dimensions, element measurement, room-area labels, text notes, native room tags, and drawing walls, doors, windows, components, columns, roofs, ceilings and floors. Drawing requests included dimension validation and rollback on rejected placements.")
bullet("Debugging and documentation.", "A text-note failure was traced to a Revit-invalid vertical-bar character in a type name. The name and fallback were corrected. The README was updated with the architecture and tool status. The project folder was renamed from revit-mcp-mine to revit-mcp.")
bullet("End-of-day direction.", "Material creation and assignment tools were prepared, and a Python replacement for the Node.js MCP server was built and tested in a portable package. The session could not write those changes into the renamed repository because its authorized workspace still pointed at the old folder. The Python migration and material changes should therefore be described as prepared, not fully applied to the repository on Day 1.")
para("Evidence at the time: the Revit 2024 add-in compiled and bridge tests passed for the new commands. Several new drawing and annotation operations had not yet been tested in a live model.")

heading("Day 2 — 8 December 2026")
heading("Making the tool usable and portable", 2)
bullet("Claude Desktop packaging.", "A desktop extension manifest and packaging script produced a .mcpb bundle for the Python MCP server. The package advertised 49 tools. A Python detection issue was fixed by using the Windows py -3 launcher. The initial extension release was designated version 1.0.0.")
bullet("Single add-in architecture.", "Investigation showed that the separate HTTP add-in required by 24 forwarded tools was not part of the distributable project. Those 24 operations were implemented in RevitModeler.dll, bringing all 49 tools through the same named-pipe add-in and removing the second add-in dependency.")
bullet("Installation and troubleshooting.", "The README was revised for engineers installing Revit 2024, the add-in manifest and DLL, Python, and the Claude Desktop extension on a Windows PC. A mismatch between the current Claude extension and an older DLL loaded by Revit was diagnosed; the user was directed to close Revit, install the matching DLL, and restart. An obsolete Revit add-in registration was also identified as the source of a startup warning.")
bullet("MEP annotation expansion.", "Three tools were added for a linked CCTV room workflow: finding rooms in linked models, finding slab or other candidate surfaces, and creating a native spot elevation. Surface discovery and spot-elevation type selection were then refined. A fourth tool, create_annotation_tag, was added for compatible native tags or loaded generic annotations. The catalog reached 53 tools.")
para("Evidence at the time: the Revit 2024 build and automated tests passed after the tool additions. Live placement of the new linked-room and spot-elevation annotations remained unverified. Repository commits on 8 December recorded the initial project state and the 49-tool execution changes; chat history records the later 53-tool additions.")

heading("Day 3 — 9 December 2026")
heading("Connecting clients and testing on a live model", 2)
bullet("Desktop client access.", "Setup guidance was prepared for Codex, Claude Desktop and Gemini through Antigravity. Claude Desktop's Revit Modeler 1.0.1 bundle was installed and shown enabled with all 53 tools advertised. A new Codex chat successfully called get_model_context and get_levels on the open Revit 2024 project, identifying FIRST FLOOR PLAN as the active view.")
bullet("Connection and code fixes.", "A Claude MCP server exit was traced to Windows text encoding when it emitted the ∅ character. UTF-8 output handling was corrected. Linked-room search gained a filter for the architectural link, and room tagging was extended for a linked room. Later cleanup removed generated Python caches, consolidated Revit transaction handling, fixed the structural wall option, and changed retry behavior to avoid repeating an edit after a lost reply.")
bullet("Live model exploration.", "In the FIRST FLOOR PLAN of project N-00615-NARD-AGP-CBT-400-0001-R24_125CS0092, the sessions inspected cable trays and supports, created tags with loaded tag families, and produced 96 multiline text notes describing 85 trays and 201 supports. A separate operation reported 190 tags (85 tray and 105 support tags) through the Revit Modeler MCP tools. Another tagging attempt reported 195 support tags through direct or alternative Revit bridges after the MCP server failed to start in that chat. These counts describe separate operations and are not cumulative.")
bullet("Observed limits.", "Some automatically placed tray tags overlapped. Tags for supports with empty SUPPORT_TAG values displayed question marks. The tools could not attach leaders or red borders to the 96 text notes, so those notes were placed beside the plan and would not update automatically when model parameters changed. Most Codex model edits in these sessions were left unsaved and unsynchronized; two manually checked support tags and a separate tray-tag operation were reported saved.")
para("Evidence at the time: seven automated tests passed after cleanup. Client launch configurations for Claude Desktop, Codex and Antigravity each loaded 53 tools and completed a get_levels request against a named-pipe test fixture. A live Codex read of the model succeeded. The code cleanup's live edit paths were not fully retested because Revit was closed during that test run.")

heading("Position at the end of Day 3")
para("The project had a Python MCP server, a Revit 2024 C# add-in, 53 advertised tools, a Claude Desktop extension, and setup instructions for desktop AI clients. It could read an open Revit model from Codex and had been used for selected tagging and annotation tasks. Automated tests and builds established that the code and local bridge worked for the tested paths. They did not establish that every tool produced the intended result in a live engineering model.")
para("The remaining engineering work was to test the newer linked-model and annotation tools end to end, improve tag placement and leader support, verify model changes visually and after saving, and document the behavior of tools that need loaded families or linked models. Electrical circuits, panels and routed wiring were identified as future tool gaps, not completed features during Days 1–3.")

heading("Evidence and reporting boundary")
para("This report was reconstructed from project chats titled “Enable Revit API Building,” “Apply Python Migration Tests,” “Fill Internship Details,” “Check Revit model access,” “Find open Revit project and view,” “Add cable tray support tags,” and “Check Revit screen visibility,” plus the repository README, desktop client guide and Git history through 9 December 2026. Git commits from 8 December include 4d9a104 (49-tool execution changes); the 9 December v2.0.0 commit is 1ce39a8. Chat messages and test results are reported as historical evidence, not as a fresh live Revit verification. Day 4 activity on 10 December is deliberately excluded.")

footer = section.footer.paragraphs[0]
footer.alignment = WD_ALIGN_PARAGRAPH.CENTER
footer.add_run("Revit Modeler internship project report, page ")
field = OxmlElement("w:fldSimple")
field.set(qn("w:instr"), "PAGE")
footer._p.append(field)

doc.save(OUTPUT)
print(OUTPUT)
