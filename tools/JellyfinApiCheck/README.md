# Jellyfin API check

A developer tool (not part of the plugin) that checks each Lumara Companion build against every
Jellyfin release it can be installed on.

Jellyfin installs a plugin build on any server at least as new as the build's target. That's why the
build compiled against 12.2 also lands on 12.0, 12.1 and every later 12.x. If a Jellyfin method the
plugin calls is missing or has changed on one of those servers, the plugin fails there with
`MissingMethodException` or `TypeLoadException`. That happened once: 10.11.11 replaced
`IUserManager.Users` with `GetUsers()`.

For every stable release from 10.11.0 on, the tool downloads Jellyfin's public assemblies from NuGet
(the same packages plugins compile against). It then lists what that release is missing:

- Jellyfin types and members the plugin references.
- Interface or abstract members a plugin class has to implement that the plugin doesn't.
- Overrides whose base member no longer exists.

It reads the files as metadata only and never runs Jellyfin code. The only site it contacts is
`api.nuget.org`.

It doesn't see calls made through reflection (`JellyfinCompat` exists for exactly those) or
behavior changes. Those need a running server.

## Run it

```sh
dotnet build LumaraCompanion.slnx -c Release
dotnet run --project tools/JellyfinApiCheck -c Release -- --plugin-bin Jellyfin.Plugin.LumaraCompanion/bin/Release
```

Options:

- `--releases 12.4.0,10.11.11` checks only those releases.
- `--oldest 10.11.0` sets the first release to check.
- `--cache <folder>` keeps the downloads somewhere other than the system temp folder.

Exit codes: 0 when every release has every API the plugin uses, 1 when one doesn't, 2 for bad
arguments.

CI runs it on every push and once a week, so a new Jellyfin release is checked without waiting for a
plugin change.
