# Privacy

The launcher has no telemetry, no analytics, no ads and no account of its own. The authors run no server for it and get no data from it.

It connects to the internet only for the reasons below. Like every web request, each one shows your IP address to that server. The launcher calls itself `SDModLauncher/1`.

| When | Server | What for |
|---|---|---|
| Start and reload | `raw.githubusercontent.com` | the mod list (`catalog.json`) |
| Start and reload | the servers named in the mod list and in each mod's `version.json` (chosen by the mod author), usually GitHub | version info, icons, banners and screenshots of all listed mods, also ones you have not installed |
| Installing or updating a mod | the download address of that mod | the mod files |
| Only when Nexus Mods is connected: start, reload, installing and updating | `api.nexusmods.com` | mod info, updates and download links. Sends your Nexus key, the launcher's name and version, and the checksum of a downloaded file to check it |
| Only when Nexus Mods is connected | Nexus picture and file servers | title pictures and mod files, without your key |
| Only when you press CONNECT | `sso.nexusmods.com` | the Nexus login, which you confirm in your browser |

Links such as Discord or a Nexus page open in your browser when you click them.

**Automatic updates** are on by default. Installed mods are updated when the launcher starts, and the active mod also when you press PLAY. Nexus mods update by themselves only with Nexus Premium. Nothing is updated before you confirm the notice on the first start. You can turn this off in the settings.

**Nexus Mods:** your key is stored only on your PC, encrypted for your Windows account, and is sent only to Nexus Mods. Your Nexus name and Premium status are saved on your PC too. DISCONNECT in the settings deletes the key, name and status from your PC. It does not cancel the key at Nexus Mods, you can do that in your Nexus account.

**On your PC:** settings, cache, log, backups and the Nexus key are in `%LOCALAPPDATA%\SDModLauncher\`. Except for the Nexus data above, nothing from there is sent anywhere. The launcher also changes files in the game folder and, if a mod needs it, game settings in `%LOCALAPPDATA%\SurrounDead\Saved\Config`. Only if you allow Nexus links, it registers itself for `nxm://` links in your Windows user registry. Turning this off restores the previous program.

Mods are made by other people and can have their own rules. The servers above have their own privacy policies.
