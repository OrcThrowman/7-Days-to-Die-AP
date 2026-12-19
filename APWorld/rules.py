from typing import TYPE_CHECKING

from worlds.generic.Rules import add_rule, set_rule


if TYPE_CHECKING:
    from .world import SevenDaysToDieWorld


# Individual challenge -> (AP item name, minimum count) it genuinely requires
# to be completable. Only challenges with a verified real dependency (a
# BlockPlace/Craft objective whose block/recipe is AP-gated, or whose
# recipe's craft_area is an AP-gated workstation with no unlocked fallback)
# are listed; everything else is reachable from a fresh character.
CHALLENGE_ITEM_REQUIREMENTS = {
    "placeDewCollector": ("Progressive Dew Collector", 1),
    "placeForge": ("Progressive Forge Crafting", 1),
    # resourceForgedIron's recipe has craft_area="forge" - needs a placed Forge.
    "craftForgedIron": ("Progressive Forge Crafting", 1),
    "placeWorkbench": ("Workbench", 1),
    # thrownAmmoPipeBomb's recipe has craft_area="workbench".
    "craftPipeBomb": ("Workbench", 1),
    "placeCementMixer": ("Cement Mixer", 1),
    # resourceConcreteMix's recipe has craft_area="cementMixer".
    "craftConcreteMix": ("Cement Mixer", 1),
    "placeChemistryStation": ("Chemistry Station", 1),
    # ammoGasCan is gated at Progressive Vehicles tier 2 by the client.
    "craftGasCan": ("Progressive Vehicles", 2),
    # The Wrench is gated at Progressive Salvage Tools tier 1 by the client.
    "harvestMechanicalParts": ("Progressive Salvage Tools", 1),
    "harvestForgedSteel": ("Progressive Salvage Tools", 1),
    "harvestElectricParts": ("Progressive Salvage Tools", 1),
}

# Forged iron for the Wrench is crafted at a Forge.
CHALLENGE_ADDITIONAL_ITEM_REQUIREMENTS = {
    "placeDewCollector": ("Workbench", 1),
    "harvestMechanicalParts": ("Progressive Forge Crafting", 1),
    "harvestForgedSteel": ("Progressive Forge Crafting", 1),
    "harvestElectricParts": ("Progressive Forge Crafting", 1),
}

BIOME_ACCESS_REQUIREMENTS = {
    "meetJen": 1,
    "gathererCoal": 1,
    "gathererPotassium": 1,
    "enterBurntForest": 1,
    "meetBob": 2,
    "gathererOilShale": 2,
    "enterDesert": 2,
    "killCoyotes": 2,
    "meetHugh": 3,
    "enterSnow": 3,
    "killMountainLion": 3,
    "meetJoel": 4,
    "enterWasteland": 4,
    "killBears": 4,
}

BIOME_ENTRANCE_REQUIREMENTS = {
    "7 Days To Die -> Burnt Forest": 1,
    "Burnt Forest -> Desert": 2,
    "Desert -> Snow": 3,
    "Snow -> Wasteland": 4,
}

LEVEL_BAND_ENTRANCE_REQUIREMENTS = {
    "7 Days To Die -> Level Band 2": (20, "Level Gate 20"),
    "Level Band 2 -> Level Band 3": (40, "Level Gate 40"),
    "Level Band 3 -> Level Band 4": (60, "Level Gate 60"),
    "Level Band 4 -> Level Band 5": (80, "Level Gate 80"),
}


def _has_biome_access(state, player, required_access):
    return state.has("Progressive Biome Access", player, required_access)


def _required_biome_access_for_tier(tier: int) -> int:
    if tier <= 1:
        return 0
    if tier <= 5:
        return tier - 1
    return 4


def set_all_rules(world: "SevenDaysToDieWorld") -> None:
    player = world.player
    multiworld = world.multiworld

    for entrance_name, required_access in BIOME_ENTRANCE_REQUIREMENTS.items():
        set_rule(
            multiworld.get_entrance(entrance_name, player),
            lambda state, required_access=required_access:
                _has_biome_access(state, player, required_access),
        )

    for entrance_name, (threshold, item_name) in LEVEL_BAND_ENTRANCE_REQUIREMENTS.items():
        if world.options.level_checks.value <= threshold:
            continue
        set_rule(
            multiworld.get_entrance(entrance_name, player),
            lambda state, item_name=item_name:
                state.has(item_name, player),
        )

    for tier in range(1, world.options.quest_goal_tier.value + 1):
        required_access = _required_biome_access_for_tier(tier)

        for quest in range(1, 11):
            location = multiworld.get_location(
                f"Tier {tier} Quest {quest}",
                player,
            )

            if tier == 1:
                set_rule(
                    location,
                    lambda state, required_access=required_access:
                        _has_biome_access(state, player, required_access),
                )
            else:
                set_rule(
                    location,
                    lambda state, tier=tier, required_access=required_access:
                        state.can_reach(
                            f"Tier {tier - 1} Quest 10",
                            "Location",
                            player,
                        ) and _has_biome_access(state, player, required_access),
                )

    all_challenges = {
        challenge_name: {
            "item_name": item_name,
            "item_count": count,
            "biome_access": 0,
        }
        for challenge_name, (item_name, count) in CHALLENGE_ITEM_REQUIREMENTS.items()
    }

    for challenge_name, biome_access in BIOME_ACCESS_REQUIREMENTS.items():
        all_challenges.setdefault(
            challenge_name,
            {"item_name": None, "item_count": 0, "biome_access": 0},
        )["biome_access"] = biome_access

    for challenge_name, requirements in all_challenges.items():
        location_name = f"Challenge: {challenge_name.lower()}"

        if location_name not in world.location_name_to_id:
            continue

        if not any(location.name == location_name for location in multiworld.get_locations(player)):
            continue

        location = multiworld.get_location(location_name, player)
        set_rule(
            location,
            lambda state, requirements=requirements:
                (
                    (
                        not requirements["item_name"] or
                        state.has(
                            requirements["item_name"],
                            player,
                            requirements["item_count"],
                        )
                    ) and
                    _has_biome_access(
                        state,
                        player,
                        requirements["biome_access"],
                    )
                ),
        )

    for challenge_name, (item_name, item_count) in CHALLENGE_ADDITIONAL_ITEM_REQUIREMENTS.items():
        location_name = f"Challenge: {challenge_name.lower()}"

        if location_name not in world.location_name_to_id:
            continue

        if not any(location.name == location_name for location in multiworld.get_locations(player)):
            continue

        add_rule(
            multiworld.get_location(location_name, player),
            lambda state, item_name=item_name, item_count=item_count:
                state.has(item_name, player, item_count),
        )

    multiworld.completion_condition[player] = lambda state: state.has("Victory", player)