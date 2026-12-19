from typing import TYPE_CHECKING
from collections.abc import Collection

from BaseClasses import Location

from . import regions

if TYPE_CHECKING:
    from .world import SevenDaysToDieWorld


# Every AP location needs a unique positive integer ID.
# We reserve:
#   1000-1099 = Tier 1 quests
#   1100-1199 = Tier 2 quests
#   1200-1299 = Tier 3 quests
#   1300-1399 = Tier 4 quests
#   1400-1499 = Tier 5 quests
#   1500-1599 = Tier 6 quests
#   3001-3100 = Reach Level checks (Reach Level 1 is 3001)
#   3101-3104 = Level 20/40/60/80 milestone checks
#   4000-4099 = RETIRED (previously challenge-group completions; replaced by
#               individual challenge locations below - do not reuse for
#               anything else so past-generated seeds/spoilers stay legible)
#   4100-4199 = Individual challenge completions (non-Gatherer)
#   4300-4399 = Individual Gatherer/Advanced Gathering challenge completions
LOCATION_NAME_TO_ID = {}

LEVEL_MILESTONE_THRESHOLDS = (20, 40, 60, 80)
LEVEL_MILESTONE_LOCATION_IDS = {
    20: 3101,
    40: 3102,
    60: 3103,
    80: 3104,
}
LEVEL_MILESTONE_ITEM_NAMES = {
    20: "Level Gate 20",
    40: "Level Gate 40",
    60: "Level Gate 60",
    80: "Level Gate 80",
}

for tier in range(1, 7):
    base_id = 900 + (tier * 100)

    for number in range(1, 11):
        LOCATION_NAME_TO_ID[f"Tier {tier} Quest {number}"] = base_id + number


def quest_location_ids_for_tier(tier: int) -> frozenset[int]:
    if tier not in range(1, 7):
        raise ValueError(f"Quest tier must be between 1 and 6; got {tier}.")

    return frozenset(
        LOCATION_NAME_TO_ID[f"Tier {tier} Quest {number}"]
        for number in range(1, 11)
    )


def has_completed_quest_tier(checked_location_ids: Collection[int], tier: int) -> bool:
    return quest_location_ids_for_tier(tier).issubset(checked_location_ids)

for number in range(1, 101):
    LOCATION_NAME_TO_ID[f"Reach Level {number}"] = 3000 + number

for threshold in LEVEL_MILESTONE_THRESHOLDS:
    LOCATION_NAME_TO_ID[f"Reach Level Milestone {threshold}"] = (
        LEVEL_MILESTONE_LOCATION_IDS[threshold]
    )

# Individual challenges (challenges.xml `challenge name="..."` attribute -
# the stable data-defined identifier, not the localized title) from the
# non-excluded groups. The four biome survival groups (Burnt/Desert/Snow/
# Wasteland) are excluded because their completion controls Progressive
# Biome Gear instead; the three Twitch-only groups (LearnTwitch, Twitch,
# Silly) have zero attached challenges in this build's data; and
# `groupCompleteChallenge` is a self-referential "redeem the whole Basics
# group" meta-entry, not a real individual objective.
STANDARD_CHALLENGE_NAMES = [
    # Basics (groupCompleteChallenge excluded)
    "redeemChallenge",
    "gatherResources",
    "craftStoneAxe",
    "gatherResourcesStoneAxe",
    "craftClothes",
    "wearClothes",
    "craftWoodClub",
    "craftBow",
    "craftArrows",
    # Homesteading
    "craftLandclaim",
    "craftBedroll",
    "craftFrameHelpers",
    "placeFrameHelpers",
    "upgradeFrameHelpers",
    "placeDoor",
    "placeStorageContainer",
    "placeTorch",
    "placeSpikeTraps",
    "upgradeToCobblestone",
    # AdvancedSurvival
    "spendSkillPoint",
    "huntAnimals",
    "harvestAnimals",
    "placeCampfire",
    "craftCharredMeat",
    "eatCharredMeat",
    "drinkWaterSource",
    "placeDewCollector",
    "killZombies",
    "craftFarmPlot",
    # Workstations
    "readMagazines",
    "scrapItems",
    "placeForge",
    "craftForgedIron",
    "placeWorkbench",
    "craftPipeBomb",
    "placeCementMixer",
    "craftConcreteMix",
    "placeChemistryStation",
    "craftGasCan",
    # Traders
    "meetRekt",
    "meetJen",
    "meetBob",
    "meetHugh",
    "meetJoel",
    "purchaseItems",
    "sellItems",
    "questComplete",
    "questTierComplete",
    "questTraderToTraderComplete",
    # Harvesting
    "harvestHoney",
    "harvestCobblestone",
    "harvestPipes",
    "harvestPolymers",
    "harvestLeather",
    "harvestRottingFlesh",
    "harvestCarParts",
    "harvestMechanicalParts",
    "harvestForgedSteel",
    "harvestElectricParts",
    # Farmer
    "farmingGoldenrod",
    "farmingChrysanthemum",
    "farmingCoffeeBeans",
    "farmingYucca",
    "farmingAloeLeaf",
    "farmingBlueberry",
    "farmingHops",
    "farmingPumpkin",
    "farmingCorn",
    "farmingPotato",
    # Healer
    "craftSplint",
    "craftFirstAidBandage",
    "healerBleeding",
    "healerInfection",
    "healerDysentery",
    "healerBrokenLeg",
    "healerBrokenArm",
    "healerConcussion",
    "healerFatigued",
    "healerLaceration",
    # Survivor
    "enterBurntForest",
    "enterDesert",
    "enterSnow",
    "enterWasteland",
    "survivorShort",
    "survivorMedium",
    "survivorLong",
    "bloodmoonSurvive1",
    # Hunter
    "killRabbits",
    "killChickens",
    "killCoyotes",
    "killDeer",
    "killSnakes",
    "killBoars",
    "killWolves",
    "killMountainLion",
    "killBears",
    "killAnyAnimal",
    # Zombies
    "killAnyZombies",
    "killVultures",
    "killLumberjack",
    "killSpider",
    "killBigMama",
    "killTourist",
    "killMutated",
    "killCop",
    "killWights",
    "killDemolitions",
]

ZOMBIE_KILL_CHALLENGE_NAMES = {
    "killAnyZombies",
    "killVultures",
    "killLumberjack",
    "killSpider",
    "killBigMama",
    "killTourist",
    "killMutated",
    "killCop",
    "killWights",
    "killDemolitions",
}

# Gatherer group - only created when include_advanced_gathering_challenges is
# enabled (excessively grindy large-quantity resource harvesting).
ADVANCED_GATHERING_CHALLENGE_NAMES = [
    "gathererWood",
    "gathererClay",
    "gathererSand",
    "gathererStone",
    "gathererIron",
    "gathererLead",
    "gathererCoal",
    "gathererPotassium",
    "gathererOilShale",
    "gathererPrecious",
]

HUNTER_CHALLENGE_NAMES = [
    "killRabbits",
    "killChickens",
    "killCoyotes",
    "killDeer",
    "killSnakes",
    "killBoars",
    "killWolves",
    "killMountainLion",
    "killBears",
    "killAnyAnimal",
]

# The vanilla engine lowercases ChallengeClass.Name at parse time
# (ChallengeClass.NewClass does `new ChallengeClass(id.ToLower())`), so the
# name reported by the C# mod at runtime is always fully lowercase regardless
# of the XML's original mixed-case `name` attribute - location names must
# match that runtime casing exactly.
for index, challenge_name in enumerate(STANDARD_CHALLENGE_NAMES):
    LOCATION_NAME_TO_ID[f"Challenge: {challenge_name.lower()}"] = 4100 + index

for index, challenge_name in enumerate(ADVANCED_GATHERING_CHALLENGE_NAMES):
    LOCATION_NAME_TO_ID[f"Challenge: {challenge_name.lower()}"] = 4300 + index


class SevenDaysToDieLocation(Location):
    game = "7 Days To Die"


def create_all_locations(world: "SevenDaysToDieWorld") -> None:
    goal_tier = world.options.quest_goal_tier.value
    level_checks = world.options.level_checks.value

    # Quest checks above the goal tier are not generated.
    for tier in range(1, goal_tier + 1):
        for number in range(1, 11):
            name = f"Tier {tier} Quest {number}"
            world.get_region(regions.region_name_for_location(name)).add_locations(
                {name: LOCATION_NAME_TO_ID[name]},
                SevenDaysToDieLocation,
            )

    goal_region = world.get_region(
        regions.region_name_for_location(f"Tier {goal_tier} Quest 10")
    )
    goal_region.add_event(
        "Quest Goal Victory",
        "Victory",
        rule=lambda state: all(
            state.can_reach(
                f"Tier {goal_tier} Quest {number}",
                "Location",
                world.player,
            )
            for number in range(1, 11)
        ),
        location_type=SevenDaysToDieLocation,
        show_in_spoiler=False,
    )

    # Only create the number of level checks selected by the player.
    for number in range(1, level_checks + 1):
        name = f"Reach Level {number}"
        world.get_region(regions.region_name_for_location(name)).add_locations(
            {name: LOCATION_NAME_TO_ID[name]},
            SevenDaysToDieLocation,
        )

    # Milestones are real, addressed checks. The associated fixed progression
    # items are placed in items.create_all_items, outside the random item pool.
    for threshold in LEVEL_MILESTONE_THRESHOLDS:
        if level_checks > threshold:
            name = f"Reach Level Milestone {threshold}"
            world.get_region(regions.region_name_for_location(name)).add_locations(
                {name: LOCATION_NAME_TO_ID[name]},
                SevenDaysToDieLocation,
            )

    # Create non-Gatherer individual challenge checks, with Hunter challenges
    # controlled by their dedicated option.
    for challenge_name in STANDARD_CHALLENGE_NAMES:
        if (
            challenge_name in HUNTER_CHALLENGE_NAMES
            and not world.options.include_hunter_challenges.value
        ):
            continue
        if (
            challenge_name in ZOMBIE_KILL_CHALLENGE_NAMES
            and not world.options.include_zombie_kill_challenges.value
        ):
            continue

        name = f"Challenge: {challenge_name.lower()}"
        world.get_region(regions.region_name_for_location(name)).add_locations(
            {name: LOCATION_NAME_TO_ID[name]},
            SevenDaysToDieLocation,
        )

    # Only create the Gatherer (Advanced Gathering) challenges when opted in.
    if world.options.include_advanced_gathering_challenges.value:
        for challenge_name in ADVANCED_GATHERING_CHALLENGE_NAMES:
            name = f"Challenge: {challenge_name.lower()}"
            world.get_region(regions.region_name_for_location(name)).add_locations(
                {name: LOCATION_NAME_TO_ID[name]},
                SevenDaysToDieLocation,
            )