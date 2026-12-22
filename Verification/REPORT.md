# Pavilion Lab verification archive

All images below are real 1440×900 Player window captures with the HUD, written by the in-app acceptance routine (not mock-ups or stitched previews).

This directory is the **local-only full evidence archive** (ignored by `.gitignore` except for this index). Portable copies of the key screenshots, result summaries and two JSON extracts are kept in [`report/`](../report/README.md).

| Folder | What it proves |
|---|---|
| `final/` | Primary final run: online map + frontier exploration + CLIP/Qwen query flow. `result.txt`: `PASS exploration=Blocked frames=625 voxels=25049 objects=34 embedded=34 matched=17 query="display stand" timeScale=1`. At ×4 speed the robot mapped 166.5 m² of observed free space, 34 nodes all embedded, then stopped safely after three low-progress checks. Query Top-1: 椅子 → #323 chair (0.285), table → #316 table (0.271), display stand → #457 stand/display (0.270). |
| `final/f9_capture/` | One real F9 export after the run, in the original file layout plus `semantic_map.json`, `occupancy.u8`, `semantic_query.json`, `semantic_objects/`. |
| `complete-run/` | Independent earlier run that reached `COMPLETE · no reachable observed frontier` (601 frames, 25,839 voxels, 35 nodes, all embedded). Its query panel used the prior 0.21 match threshold, so use `final/` for final threshold statistics. |
| `autostart/` | Cold-start test with no model service running: the Player launched the bundled `serve.py`, loaded CLIP ViT-B/16 + Qwen2.5-0.5B on CUDA, completed the flow, and terminated its Python process on exit. It stopped safely (`Blocked`) on a different route; the top `display stand` hit was a table, kept as honest evidence of CLIP's zero-shot ranking noise. |
| `smoke/` | Unmodified manual smoke interface: `PASS displacement=2.745m trajectory=21 frames=23 boxes=21 validDepth=47561 chaseRender=True`. |

## Recommended screenshots

- `final/03_explore_finished.png` — frontier exploration with map metrics, safety stop state and plan log
- `final/01_map.png` — oblique top-down coloured voxel map + observed object boxes
- `final/04_query_chair_zh.png` — Chinese query, Top-K multiple chair instances, blue-to-yellow cosine colour, evidence crop
- `final/04_query_table.png` — table query top-1
- `final/04_query_display_stand.png` — display-stand query top-1 (#457 stand / display)
- `final/05_manual_preserved.png` — manual chase view and original sensor console (no semantic overlay contamination)
- `complete-run/03_explore_finished.png` — COMPLETE state from the independent run

## Reproduction

Run `Builds/Windows/PavilionLab.exe` normally for manual mode and the stage tabs. For the automated windowed check used here:

```powershell
$out = 'E:\Projects\校内实训\PavilionLab\Verification\rerun'
& 'E:\Projects\校内实训\PavilionLab\Builds\Windows\PavilionLab.exe' `
  -screen-fullscreen 0 -screen-width 1440 -screen-height 900 -force-d3d11 `
  -pavilionAuto $out -logFile "$out\player.log"
```

The `-pavilionAuto` mode accepts either `COMPLETE` or `BLOCKED` as a finished exploration (`result.txt` records which); the latter is the intended safe stop after repeated low progress. Normal startup never auto-drives.

See the project [report/report.md](../report/report.md) §5 for architecture, model setup, thresholds, F9 appendix and limitations.
