# Jellyfin Trailer Download Manager 0.5.5.0

- Added Jellyfin's uninstall lifecycle callback to remove the plugin's managed downloader directory and XML configuration when Trailer Manager is actually uninstalled. Ordinary plugin updates continue preserving user settings and runtime state.
- Stops active downloader/installer child processes before deleting managed files; if a process cannot be stopped safely, cleanup aborts rather than deleting files underneath it.
- Installs Deno privately inside the managed downloader directory when Node.js 22+ is not already available.
- Keeps Deno, yt-dlp/XDG, and pip caches inside the managed downloader directory so uninstall removes plugin-specific runtime caches.
- Leaves shared system dependencies such as Python and FFmpeg untouched.
- Built for Jellyfin 10.11.x (targetAbi 10.11.0.0).

