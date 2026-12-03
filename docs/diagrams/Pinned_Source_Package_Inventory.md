# Pinned source package inventory

GitHub Git Trees API recursive=true; truncated=false; 10706 entries; 2026-12-02.
Commit 9b2d9df28e52bf1bc4cde7836d243629d09aafcb
Tree e93b38447d5ae70c2dab9345b60277bf0a4493e9

Backend API: Common, Configurations, Content, Controllers, DTOs, Data, Entities, Enums, Health, Legal, Migrations, Properties, Repositories, Services, Shared.

Unity Assets/Scripts: AI, AlienHunt, Api, Audio, Auth, Cinematics, Core, Doors, EnergyCore, Gameplay, Hiding, Interaction, Inventory, MatchFlow, Networking, Pets, Player, PowerPuzzle, Profile, RelayA, RelayB, Security, Settings, TeamTools, Telemetry, Tools, UI, Voice.
Unity Assets/_Project/Scripts: Networking, UI.
Unity Assets/Salvage: Art, Editor, Lighting, Navigation, Resources, Runtime, Scenes, Shaders.
Web root: public, src, tests; src: app, components, content, lib.

Reproduce: `git ls-tree -r --name-only 9b2d9df28e52bf1bc4cde7836d243629d09aafcb` and group direct-child directories; selected inventory, not a dependency graph.
