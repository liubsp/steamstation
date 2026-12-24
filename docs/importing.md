# Importing settings

General, *Import* reads a file that SteamStation exported, or a settings
snapshot of the PowerShell prototype it grew out of. It shows what the file
holds and replaces the settings only once you confirm. The file itself is
never changed.

The access token is in neither kind of file, and the TV tests are run again
after an import. From a prototype snapshot, displays come over only as hints:
choose the play screen again. Turn the prototype's own automation off, or both
will switch.

Synthetic snapshots of both prototype schemas are in
`tests/fixtures/prototype/`.
