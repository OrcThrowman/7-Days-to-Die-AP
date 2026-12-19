from collections.abc import Mapping
from typing import Any

from worlds.AutoWorld import World

from . import items, locations, regions, rules, web_world
from . import options as seven_days_to_die_options


class SevenDaysToDieWorld(World):
    """
    Archipelago integration for 7 Days to Die.

    The initial implementation provides:
    - 60 tiered quest checks
    - 0-100 configurable level checks
    """

    game = "7 Days To Die"
    web = web_world.SevenDaysToDieWebWorld()

    options_dataclass = seven_days_to_die_options.SevenDaysToDieOptions
    options: seven_days_to_die_options.SevenDaysToDieOptions

    location_name_to_id = locations.LOCATION_NAME_TO_ID
    item_name_to_id = items.ITEM_NAME_TO_ID

    origin_region_name = "7 Days To Die"

    def create_regions(self) -> None:
        regions.create_and_connect_regions(self)
        locations.create_all_locations(self)

    def set_rules(self) -> None:
        rules.set_all_rules(self)

    def create_items(self) -> None:
        items.create_all_items(self)

    def create_item(self, name: str) -> items.SevenDaysToDieItem:
        return items.create_item(self, name)

    def get_filler_item_name(self) -> str:
        return items.get_filler_item_name(self)

    def finalize_multiworld(self) -> None:
        # Core fill has no per-location class weights, so only swap non-progression items.
        weights = self.options.survival_check_item_weights.value
        categories = ("Filler", "Useful")
        if not any(weights.get(category, 0) > 0 for category in categories):
            raise ValueError("Timed survival item weights must include a positive Filler or Useful weight.")

        survival_names = {
            "Challenge: survivorshort",
            "Challenge: survivormedium",
            "Challenge: survivorlong",
        }
        survival_locations = [
            location
            for location in self.multiworld.get_locations(self.player)
            if location.name in survival_names
        ]
        state = self.multiworld.state

        def category_for(item):
            if item.advancement:
                return None
            return "Useful" if item.useful else "Filler"

        locations = self.multiworld.get_locations(self.player)
        for location in survival_locations:
            item = location.item
            if item is None or location.locked:
                continue

            current_category = category_for(item)
            if current_category is None:
                continue

            desired_category = self.random.choices(
                categories,
                weights=[weights.get(category, 0) for category in categories],
                k=1,
            )[0]
            if desired_category == current_category:
                continue

            candidates = [
                candidate
                for candidate in locations
                if candidate.name not in survival_names
                and candidate.item is not None
                and not candidate.locked
                and category_for(candidate.item) == desired_category
                and location.can_fill(state, candidate.item, check_access=False)
                and candidate.can_fill(state, item, check_access=False)
            ]
            if not candidates:
                continue

            candidate = self.random.choice(candidates)
            location.item, candidate.item = candidate.item, item
            location.item.location = location
            candidate.item.location = candidate

    def fill_slot_data(self) -> Mapping[str, Any]:
        return self.options.as_dict(
            "level_checks",
            "quest_goal_tier",
            "death_link",
            toggles_as_bools=True,
        )