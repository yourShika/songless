# Upstream: the macOS app and the hosted sync

Songless began as a fork of [OpenMusic](https://github.com/opencoredev/openmusic). Its macOS app and its hosted sync (accounts through Clerk, a Convex backend) are still in this repository, but Songless doesn't release, deploy or support them. The iPhone and Windows apps have no account; their devices meet through the [Songless Hub](../../hub/README.md).

The code stays because the Mac app builds and tests the Swift packages the iPhone app uses, and so changes from upstream can still be read and taken over. These pages describe it as it was in the fork; they change only when that code does.

| Page | About |
| --- | --- |
| [mac-app.md](mac-app.md) | The macOS app (`Sources/OpenMusic/`, `Resources/`): building, signing and the Keychain service, columns and frame timing, playlist edits, its sync, first run, Spotify, troubleshooting |
| [sync-design.md](sync-design.md) | The hosted sync's contract between backend and client |
| [accounts-design.md](accounts-design.md) | Accounts, device approval, the sign-in key, the threat model |
| [self-hosting.md](self-hosting.md) | Running that sync server yourself |
| [hosted-sync-privacy.md](hosted-sync-privacy.md) | What OpenMusic's hosted server stores |
| [maintainers.md](maintainers.md) | Building on a Mac over SSH, installing on devices, the Convex deployments, the Windows VM, review screenshots. The Mac and VM scripts also work for the iPhone and Windows apps |
| [history.md](history.md) | Migrations, removed features and verification runs, from OpenMusic's time |
