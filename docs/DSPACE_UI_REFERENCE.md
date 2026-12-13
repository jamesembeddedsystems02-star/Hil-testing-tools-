# dSPACE interface research and Global Scalar UI requirements

Reference study, not a claim of dSPACE compatibility. Public screenshots and tutorial descriptions reviewed; full video playback and authenticated help were not available. The proposed design is independently branded.

| Workspace | Reference | Proposed functionality |
|---|---|---|
| Configuration | [Getting Started with ConfigurationDesk](https://www.dspace.com/en/pub/home/medien/videos/tutorials/configurationdesk_videos.cfm) | Project tree, hardware topology, signal-chain canvas, model interfaces, properties and build/conflict panel |
| Measurement | [ControlDesk demonstrations](https://www.dspace.com/en/pub/home/medien/videos/productvideos/video_controldeskng.cfm) | Variable browser, instrument palette, gauges, live plots, measurement recording and calibration |
| Automation | [AutomationDesk demonstrations](https://www.dspace.com/en/pub/home/medien/videos/productvideos/video_automationdesk.cfm) | Test project tree, sequence/block editor, signal assertions, platform access, results |
| Model | [First Steps with ASM](https://www.dspace.com/en/pub/home/medien/videos/tutorials/videos_asmfirststeps.cfm) | Parameter sets, roads, routes, maneuvers and scenarios |
| Motion | [MotionDesk tutorial](https://www.dspace.com/en/ltd/home/support/documentation.cfm?Language=en-us&Release=RLS2023-A&externalid=Topic_46f40fe0-1df6-4421-b146-f93d883b1300_--_&helpsetid=MotionDeskTutorial) | Scene tree, vehicle/traffic visualization, camera and playback controls |
| Bus | [Bus Manager CAN/LIN tutorial](https://www.dspace.com/en/pub/home/medien/videos/tutorials/video_busmanagercfgdesk_intro.cfm) | ECU/message/PDU/signal tree, mapping table, validation panel; Bus Manager is a ConfigurationDesk feature |

YouTube: [ControlDesk introduction](https://www.youtube.com/watch?v=HaX-9r6O0M8), [AutomationDesk introduction](https://www.youtube.com/watch?v=_BHDcLw_paM), [ModelDesk parameter sets](https://www.youtube.com/watch?v=72KDLo-NCgo).

## Shell and context menus

A single Global Scalar launcher should open six selectable workspaces inside one window, each with a contextual toolbar, project/variable browser, central editor, property inspector and bottom log/results pane. Resizable pane splitters are implemented. PR #4 adds individual pane Float/Dock Back controls; PR #4 adds a drag-to-original-slot handle, a keyboard-accessible Dock now command and persistent pane visibility/floating bounds. Dragging into arbitrary dock regions, tabbed docking groups, auto-hide and saving full dock layouts remain future milestones.

Right-click actions should depend on object type: project (new/open/save), model or channel (inspect/map/validate), signal (copy/add to plot), test (run/edit/duplicate/export), scenario (edit/reset), and simulated bus message (inspect/configure). Do not enable actions without working implementation. Hardware deployment and electrical fault injection remain unavailable until physical safety and driver gates pass.

## Screenshot references (external, not screenshots of Global Scalar)

- [AutomationDesk platform access screenshot](https://d2368tcediwknr.cloudfront.net/video/products/AutomationDesk/dSPACE-AutomationDesk2_Platform_1280x720_2015-03_English.png)
- [Bus Manager context menu screenshot](https://d2368tcediwknr.cloudfront.net/video/tutorials/configurationdesk/ConfigurationDesk_BusManager_CANLIN.png)
- [ModelDesk road configuration screenshot](https://d2368tcediwknr.cloudfront.net/video/products/ASM/ASM-Tutorials/dSPACE_ASM-1stSteps05-1stRoad-2_1920x1080_2021-04_EN.png)
- [MotionDesk traffic visualization screenshot](https://d2368tcediwknr.cloudfront.net/video/blogs/SmartLoggingII/dSPACE-Blog_RecordingVirtualScene_1920x1080_20220818.png)

## Acceptance gates

- All navigation opens distinct workspaces and preserves simulation state.
- Context actions are tested for correct selection, command execution and disabled states.
- Run Windows build and virtual regression suite; manually verify actual GUI and capture its screenshots.
- The current source has basic configuration, measurement, scenario and automation tabs. No claim of full docking, physical ECU support or production HIL validation.
