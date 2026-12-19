from typing import TYPE_CHECKING

from BaseClasses import Item, ItemClassification

from . import locations

if TYPE_CHECKING:
    from .world import SevenDaysToDieWorld


FILLER_ITEM_CATEGORIES = {
    "Food Bundle": ["questRewardT2FoodBundle", "questRewardT3FoodBundle", "questRewardT4FoodBundle"],
    "Farming Bundle": ["questRewardFarmT1Bundle", "questRewardFarmT2Bundle", "questRewardFarmT3Bundle"],
    "Ammo Bundle": ["questRewardAmmoCraftingBundle"],
    "Mods Bundle": ["questRewardT1MeleeModsBundle", "questRewardT1RangedModsBundle"],
    "Skill Books Bundle": ["questRewardT1SkillMagazineBundle", "questRewardT1BookBundle", "questRewardT2BookBundle", 
                           "questRewardT3BookBundle", "questRewardT4BookBundle", "questRewardT5BookBundle"],
}

# Trap items (non-progression filler items with special effects)
TRAP_ITEMS = {
    "Dysentery Trap",
    "Sprained Leg Trap",
    "Horde Trap",
    "Big Mama Trap",
    "Nudity Trap",
    "Winded Trap",
}

ITEM_NAME_TO_ID = {
    "Food Bundle": 2,
    "Farming Bundle": 3,
    "Ammo Bundle": 4,
    "Mods Bundle": 5,
    "Skill Books Bundle": 6,
    "Talent Point": 7,
    "Progressive Forge Crafting": 8,
    "Progressive Chicken Coop": 9,
    "Progressive Dew Collector": 10,
    "Progressive Apiary": 11,
    "Workbench": 12,
    "Cement Mixer": 13,
    "Chemistry Station": 14,
    "Combining Station": 15,
    "Progressive Biome Access": 16,
    "Progressive Harvesting Tools": 17,
    "Progressive Repair Tools": 18,
    "Progressive Salvage Tools": 19,
    "Progressive Knuckles": 20,
    "Progressive Blades": 21,
    "Progressive Clubs": 22,
    "Progressive Sledgehammers": 23,
    "Progressive Spears": 24,
    "Progressive Bows": 25,
    "Progressive Backpacks": 44,
    "Progressive Handgun Crafting": 26,
    "Progressive Shotguns": 27,
    "Progressive Rifles": 28,
    "Progressive Machine Guns": 29,
    "Progressive Explosives": 30,
    "Progressive Robotics": 31,
    "Progressive Electrician": 33,
    "Progressive Traps": 34,
    "Progressive Vehicles": 35,
    "Progressive Armor Crafting": 32,
    "Dysentery Trap": 37,
    "Sprained Leg Trap": 38,
    "Horde Trap": 39,
    "Drunk Trap": 40,
    "Big Mama Trap": 41,
    "Nudity Trap": 42,
    "Winded Trap": 43,
    "Level Gate 20": 45,
    "Level Gate 40": 46,
    "Level Gate 60": 47,
    "Level Gate 80": 48,
}

# Progressive workstation categories and the number of copies of each that
# must always be in the item pool (4 tiers for the progressive ones, 1 for
# the single-stage station unlocks). Names/counts must match the client's
# ProgressiveCraftingItemToCategory table in TestMod.cs exactly.
WORKSTATION_ITEM_COUNTS = {
    "Progressive Forge Crafting": 4,
    "Progressive Chicken Coop": 4,
    "Progressive Dew Collector": 4,
    "Progressive Apiary": 4,
    "Workbench": 1,
    "Cement Mixer": 1,
    "Chemistry Station": 1,
    "Combining Station": 1,
}

# Non-workstation guaranteed items, same guarantee pattern as
# WORKSTATION_ITEM_COUNTS (always included, never randomly omitted as filler).
# Classification is decided separately: names also listed in USEFUL_ITEMS are
# useful, the rest are progression.
# Weapon/tool copy counts are the verified number of RegisterTier calls per
# category in the client's ApRecipeGate.RecipeTierMap (TestMod.cs); Armor
# uses ApRecipeGate.ArmorMaxQuality (5), its own separate quality-cap
# mechanism rather than RecipeTierMap tiers.
OTHER_GUARANTEED_ITEM_COUNTS = {
    "Progressive Biome Access": 4,
    "Progressive Harvesting Tools": 3,
    "Progressive Repair Tools": 2,
    "Progressive Salvage Tools": 3,
    "Progressive Knuckles": 2,
    "Progressive Blades": 2,
    "Progressive Clubs": 2,
    "Progressive Sledgehammers": 2,
    "Progressive Spears": 2,
    "Progressive Bows": 4,
    "Progressive Backpacks": 3,
    "Progressive Handgun Crafting": 4,
    "Progressive Shotguns": 3,
    "Progressive Rifles": 3,
    "Progressive Machine Guns": 3,
    "Progressive Explosives": 4,
    "Progressive Robotics": 4,
    "Progressive Electrician": 4,
    "Progressive Traps": 4,
    "Progressive Vehicles": 5,
    "Progressive Armor Crafting": 5,
}

# The 22 items below are classified as useful instead of progression. No logic
# rule requires them. Talent Point is created separately from the guaranteed
# dicts; the others are also in a guaranteed-count dict, which keeps their
# pool counts.
USEFUL_ITEMS = {
    "Talent Point",
    "Progressive Knuckles",
    "Progressive Blades",
    "Progressive Clubs",
    "Progressive Sledgehammers",
    "Progressive Spears",
    "Progressive Bows",
    "Progressive Handgun Crafting",
    "Progressive Shotguns",
    "Progressive Rifles",
    "Progressive Machine Guns",
    "Progressive Explosives",
    "Progressive Armor Crafting",
    "Progressive Chicken Coop",
    "Progressive Apiary",
    "Combining Station",
    "Progressive Harvesting Tools",
    "Progressive Repair Tools",
    "Progressive Backpacks",
    "Progressive Robotics",
    "Progressive Electrician",
    "Progressive Traps",
}

# Workstation and guaranteed items that are not in USEFUL_ITEMS; these are
# classified as progression.
PROGRESSION_ITEMS = {
    *WORKSTATION_ITEM_COUNTS,
    *OTHER_GUARANTEED_ITEM_COUNTS,
    *locations.LEVEL_MILESTONE_ITEM_NAMES.values(),
} - USEFUL_ITEMS


class SevenDaysToDieItem(Item):
    game = "7 Days To Die"


def create_item(world: "SevenDaysToDieWorld", name: str) -> SevenDaysToDieItem:
    if name in PROGRESSION_ITEMS:
        classification = ItemClassification.progression
    elif name in USEFUL_ITEMS:
        classification = ItemClassification.useful
    elif name in TRAP_ITEMS:
        classification = ItemClassification.trap
    else:
        classification = ItemClassification.filler

    return SevenDaysToDieItem(
        name,
        classification,
        ITEM_NAME_TO_ID[name],
        world.player,
    )


def create_all_items(world: "SevenDaysToDieWorld") -> None:
    # These progression markers are awarded only after their matching
    # addressed milestone location is checked; they are fixed and never enter
    # the random item pool.
    for threshold, item_name in locations.LEVEL_MILESTONE_ITEM_NAMES.items():
        if world.options.level_checks.value > threshold:
            location = world.multiworld.get_location(
                f"Reach Level Milestone {threshold}",
                world.player,
            )
            location.place_locked_item(create_item(world, item_name))

    unfilled_location_count = len(world.multiworld.get_unfilled_locations(world.player))

    talent_point_count = world.options.level_checks.value

    for _ in range(talent_point_count):
        world.multiworld.itempool.append(
            create_item(world, "Talent Point")
        )

    workstation_item_count = 0
    for item_name, count in WORKSTATION_ITEM_COUNTS.items():
        for _ in range(count):
            world.multiworld.itempool.append(
                create_item(world, item_name)
            )
        workstation_item_count += count

    other_guaranteed_item_count = 0
    for item_name, count in OTHER_GUARANTEED_ITEM_COUNTS.items():
        for _ in range(count):
            world.multiworld.itempool.append(
                create_item(world, item_name)
            )
        other_guaranteed_item_count += count

    filler_count = (
        unfilled_location_count - talent_point_count - workstation_item_count -
        other_guaranteed_item_count
    )

    for _ in range(filler_count):
        item_name = get_filler_item_name(world)
        world.multiworld.itempool.append(
            create_item(world, item_name)
        )


def get_filler_item_name(world: "SevenDaysToDieWorld") -> str:
    # Randomly choose between regular filler categories and trap items
    all_filler_options = list(FILLER_ITEM_CATEGORIES.keys()) + sorted(TRAP_ITEMS)
    return world.random.choice(all_filler_options)