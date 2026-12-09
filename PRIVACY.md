# Privacy policy

Now Playing is a local Windows tray application. It does not include analytics, telemetry, advertising, or crash reporting.

## Data the app handles

- **Windows media session:** song, artist, album, cover art, playback position, and playback controls are read locally from Windows.
- **Spotify Web API:** if you connect Spotify and the now-playing source is the Web API (the default while connected), the app sends the access token to `api.spotify.com` to read the current playback state and to send play/pause/next/previous commands. The refresh token is stored encrypted with Windows DPAPI in `%APPDATA%\NowPlaying\config.json`. Selecting **Local session** stops these API requests while keeping the encrypted token for when you switch back.
- **Deezer:** when the local Windows media session is the source and release-year lookup is enabled, the app sends only the song title, artist, and album to `deezer.com` to find the release year. This can be disabled in Settings.
- **Local cache:** cover art, title, artist, album, and year are cached locally in `%LOCALAPPDATA%\NowPlaying\cache` (or `%APPDATA%\NowPlaying` if needed) to avoid repeat downloads.
- **Playlist membership:** to show which of your editable playlists contain the current track, the app stores those playlists' Spotify track ids in `%APPDATA%\NowPlaying\playlist-membership.json`. The list stays on the machine and is not sent anywhere.

No data is sent to the application author. The app does not collect or transmit personal information beyond the requests described above.

## Third-party services

- Spotify: <https://www.spotify.com/legal/privacy-policy/>
- Deezer: <https://www.deezer.com/legal/privacy>

## Removing data

- Disconnect Spotify in **Settings** to remove the stored refresh token.
- Delete `%APPDATA%\NowPlaying` and `%LOCALAPPDATA%\NowPlaying\cache` to remove all local settings and cache data.
