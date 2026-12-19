# 7 Days To Die Archipelago

**Archipelago Implementation for 7 Days To Die**

## Installation

### Install the APWorld

Grab the Archipelago.rar and APworld from the releases page.


You can install the APWorld in either of two ways:

* **Automatic:** Double-click the `.apworld` file and allow Archipelago to install it.
* **Manual:** Place the `.apworld` file in your `Archipelago\custom_worlds` folder.

### Install the 7 Days To Die mod

Extract `Archipelago.rar` into your 7 Days To Die `Mods` folder.

Your installation should look like:

```text
7 Days To Die
└── Mods
    ├── 0_TFP_Harmony
    └── Archipelago
```

### Disable Easy Anti-Cheat

Make sure **Easy Anti-Cheat is disabled** when launching 7 Days To Die through Steam.

The Archipelago client requires the game to be running without Easy Anti-Cheat.

## Generating a Multiworld

* Download and configure the included YAML file. (or create your own by choosing "Generate Template Options" on the Archipelago launcher. This will be placed in your `Archipelago>Players>Templates` Folder, as "7 Days To Die.yaml"
* Place your configured YAML file into your `Archipelago>Players` Folder.
* In your Archipelago client, choose `Generate`. This will place a generated .zip file under `Archipelago>Output`
* Upload this output file at [Archipelago's upload page](https://archipelago.gg/start-playing) by choosing `Host Pregenerated game` and choosing your outputted .zip

## Connecting to an Archipelago World

* Launch the **7 Days To Die** client through the Archipelago Launcher. Launching the client before the game is highly recommended.
* Enter your Archipelago room connection information:

   * Room address
   * Slot name
   * Password, if one was set, If not keep it blank.
* Connect to the room.
* Load into a **fresh save**.
* Play normally and receive your Archipelago progression through the client.

Minor issues may arise if checks are completed in game while not connected through the client to your room. In the event this happens, a full restart of both the game and client will solve this.


### How the randomizer works

Crafting recipes for all workstations, weapons, armor vehicles and biome progression items are locked behind the multiworld. 
Check Locations inlude:
* Quests tiers from traders (tied to progressive biome access items)
* Leveling up
* Challenges

Received items control your ability to craft recipes to progress your game, Such as:
* Progressive weapon recipes
* Progressive Workstation unlocks
* Progressive Armor quality

Goals are configurable through the yaml, all of which require you to complete 10 quests of a selected quest tier.

## AI disclosure
 I use AI to clean up code and catch mistakes I've made, and to help me pinpoint where problems i come across lie, As well as to make targeted changes. The AP implementation and design decisions are entirely my own.

## Source Code

This repository includes the source code for the 7 Days To Die Archipelago implementation.

APWorld: The APWorld/ folder contains the Python source for world generation, items, locations, options, and progression logic.

C# Mod: The Archipelago.cs, Archipelago.csproj, and modinfo.xml files in the repository root contain the game's mod source code and project configuration.

Building the C# Mod

The C# project targets .NET Framework 4.8 and references assemblies provided by the 7 Days To Die game installation and the TFP Harmony mod.

The project currently uses local file paths for these dependencies, so developers will need to adjust the references in Archipelago.csproj to match their own installation before building.

The compiled mod DLL is distributed separately with the releases.
