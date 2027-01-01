# Changelog

## 0.1.2 Beta

### Window Camera

- Switch the desktop monitor to VaM's Window Camera to use DLSS Super Resolution (SR) and Neural Rendering (NR) on that view.
- The small live preview runs NR with its own frame history. The VR spectator view remains untested.

### Motion and image quality

- Reduced repeated outlines behind moving hair and shoulders during fast camera turns. NOVA now tracks the NR contribution separately and discards more history on newly exposed surfaces.
- Corrected vertical motion vectors for SR and adjusted camera jitter.
- NR uses preset 2. Enhanced and Ultra apply local tone only on the first pass to reduce lighting shifts.
- Light Guard defaults to **0% (off)**. Increase it to limit brightness changes when turning the camera. Existing settings are preserved. Double-click the slider to reset it to 0%.

### Fixes

- Changing NR quality, look or strength keeps the rendering context alive. This removes the long reinitialization pause observed when switching quality.
- NOVA checks the native adapter path, required functions and render callbacks before use. Missing or incompatible files now produce a diagnostic instead of the repeated null-pointer error.
- Fixed garbled resolution and processing order labels in the SR menu.

### Installation and known issues

Close VaM and merge the Windows release ZIP's BepInEx folder into the VaM directory. Replace both the plugin and its native adapter together. Both NVIDIA runtime DLLs are included. Keep your existing BepInEx configuration.

**VR users should disable ASW.** Synthesized frames can cause rippling edges and wobble. Fine detail shimmer and changes in facial shading can still occur during motion. First-time NR initialization may briefly pause rendering.
