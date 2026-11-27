# Card Vault

An Inscryption mod that adds a **Card Vault** node to the Act 1 map. Lock up to 3 cards from your deck in an old iron-bound chest, and take them back the next time you find a vault — later in the same run, or in a future run.

## How it plays

When you reach a Card Vault, Leshy describes an old chest on the table:

- **The chest row** — cards you stored earlier lie face-up behind the slab. **Click a card to take it back** into your deck.
- **The slab** — click it to spread out your deck and pick a card.
- **The stone** — press it to lock the card on the slab inside the chest. It then shows up in the chest row, so you can still change your mind.
- **Leave** — press the stone with the slab empty.

Cards keep their upgrades in the chest: Goobert's paint, campfire buffs, sigils added at the sigil stones, and so on.

## Rules

- The chest holds **3 cards** and is saved between runs. It works in both story mode and Kaycee's Mod.
- You can't store a card if your deck would drop below **4 cards**.
- Leshy's talking story cards (Stoat, Stinkbug, Wolf) can't be stored.
- A stored card whose mod is no longer installed stays safely in the chest until that mod is back.

## Settings

After the first launch, these appear in `BepInEx/config/claude.inscryption.cardvault.cfg` (or under **Card Vault** in r2modman's config editor):

| Setting | Default | What it does |
|---|---|---|
| Vault Size | 3 | How many cards the chest can hold |
| Minimum Deck Size | 4 | Your deck can't go below this by storing |
| Classic Window | false | Use a pop-up window instead of the table with cards, slab and stone |
| Window Scale | 1 | Size of the pop-up window |

If anything goes wrong on the table, the vault switches to the pop-up window for that visit, so a run never gets stuck.

## Install

Requires [BepInExPack Inscryption](https://thunderstore.io/c/inscryption/p/BepInEx/BepInExPack_Inscryption/) and the [Inscryption API](https://thunderstore.io/c/inscryption/p/API_dev/API/) (2.24 or newer).

1. Download `release/CardVault.dll` from this repository.
2. Put it in `BepInEx/plugins/CardVault/` inside your game folder or your r2modman profile.

## Build from source

`build.ps1` compiles `CardVault.cs` with the C# compiler that ships with the Unity 2019.4.24f1 editor, references the game's managed libraries, BepInEx and the Inscryption API, and installs the DLL into the r2modman **Default** profile. Edit the paths at the top of the script if your Unity, Steam or r2modman folders are somewhere else.

```powershell
.\build.ps1
```

## How it works

The node is registered with the Inscryption API's `NewNodeManager`. On the table it reuses the game's own pieces — the sacrifice altar's card slab and confirm stone, the deck pile, and the reward-card prefab — so it looks and plays like a vanilla node. The chest's contents are saved in the API's modded save file with the game's own serializer, so card modifications survive between runs.

## License

[MIT](LICENSE)
