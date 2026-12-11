// The models and the pure logic (song matching, Flow's plan, the bot-check pause, the play log's statistics, …) live in
// SonglessLogic, a Foundation-only target that builds and tests on Linux too. Everything that imports OpenMusicCore
// sees them as before.
@_exported import SonglessLogic
