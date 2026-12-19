from typing import TYPE_CHECKING

from BaseClasses import Region

if TYPE_CHECKING:
    from .world import SevenDaysToDieWorld


BIOME_REGION_NAMES = (
    "Burnt Forest",
    "Desert",
    "Snow",
    "Wasteland",
)

LEVEL_BAND_REGION_NAMES = (
    "Level Band 2",
    "Level Band 3",
    "Level Band 4",
    "Level Band 5",
)

BIOME_CHALLENGE_REGIONS = {
    "meetjen": "Burnt Forest",
    "gatherercoal": "Burnt Forest",
    "gathererpotassium": "Burnt Forest",
    "enterburntforest": "Burnt Forest",
    "meetbob": "Desert",
    "gathereroilshale": "Desert",
    "enterdesert": "Desert",
    "killcoyotes": "Desert",
    "meethugh": "Snow",
    "entersnow": "Snow",
    "killmountainlion": "Snow",
    "meetjoel": "Wasteland",
    "enterwasteland": "Wasteland",
    "killbears": "Wasteland",
}


def region_name_for_location(location_name: str) -> str:
    if location_name.startswith("Reach Level "):
        if location_name.startswith("Reach Level Milestone "):
            level = int(location_name.removeprefix("Reach Level Milestone "))
        else:
            level = int(location_name.removeprefix("Reach Level "))
        if level <= 20:
            return "7 Days To Die"
        if level <= 40:
            return "Level Band 2"
        if level <= 60:
            return "Level Band 3"
        if level <= 80:
            return "Level Band 4"
        return "Level Band 5"

    if location_name.startswith("Tier ") and " Quest " in location_name:
        tier = int(location_name.split(" ", 2)[1])
        if tier == 1:
            return "7 Days To Die"
        if tier == 2:
            return "Burnt Forest"
        if tier == 3:
            return "Desert"
        if tier == 4:
            return "Snow"
        return "Wasteland"

    if location_name.startswith("Challenge: "):
        challenge_name = location_name.removeprefix("Challenge: ")
        return BIOME_CHALLENGE_REGIONS.get(challenge_name, "7 Days To Die")

    return "7 Days To Die"


def create_and_connect_regions(world: "SevenDaysToDieWorld") -> None:
    root_region = Region(
        "7 Days To Die",
        world.player,
        world.multiworld,
    )
    world.multiworld.regions.append(root_region)

    level_checks = world.options.level_checks.value
    relevant_level_bands = [
        region_name
        for band_index, region_name in enumerate(LEVEL_BAND_REGION_NAMES, start=1)
        if level_checks > band_index * 20
    ]

    level_band_regions = []
    for region_name in relevant_level_bands:
        region = Region(region_name, world.player, world.multiworld)
        world.multiworld.regions.append(region)
        level_band_regions.append(region)

    previous_region = root_region
    for region in level_band_regions:
        world.create_entrance(
            previous_region,
            region,
            name=f"{previous_region.name} -> {region.name}",
        )
        previous_region = region

    previous_region = root_region
    for region_name in BIOME_REGION_NAMES:
        region = Region(region_name, world.player, world.multiworld)
        world.multiworld.regions.append(region)
        world.create_entrance(
            previous_region,
            region,
            name=f"{previous_region.name} -> {region_name}",
        )
        previous_region = region