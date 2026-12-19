from dataclasses import dataclass

from Options import OptionCounter, OptionError, PerGameCommonOptions, Range, Choice, DeathLink, Toggle


class LevelChecks(Range):
    """
    Number of level-up checks included in the game.
    """

    display_name = "Level Checks"

    range_start = 0
    range_end = 100
    default = 100


class QuestGoalTier(Choice):
    "Quest tier completion required to achieve victory. Ten quests are required for each tier."

    display_name = "Quest Goal Tier"
    option_tier_2 = 2
    option_tier_3 = 3
    option_tier_4 = 4
    option_tier_5 = 5
    default = 5


class IncludeAdvancedGatheringChallenges(Toggle):
    """
    Include the 10 "Gatherer" challenge locations (large resource-gathering
    quotas). These are excluded by default because they are considerably
    more grindy than the other challenge checks.
    """

    display_name = "Include Advanced Gathering Challenges"
    default = False


class IncludeHunterChallenges(Toggle):
    """
    Include the 10 Hunter challenge locations to hunt wildlife. This can be very time consuming, and relies on the random spawning of wildlife.
    """

    display_name = "Include Hunter Challenges"
    default = False


class IncludeZombieKillChallenges(Toggle):
    """Include challenges that require killing specific zombie types. These can be incredibly grindy, and require rare zombies to appear."""

    display_name = "Include Zombie Kill Challenges"
    default = False


class SurvivalCheckItemWeights(OptionCounter):
    """Changes what items are placed behind more tedious real life timed survival checks."""

    display_name = "Timed Survival Check Item Weights"
    valid_keys = {"Filler", "Useful"}
    min = 0
    default = {"Filler": 50, "Useful": 0}

    def verify(self, world, player_name, plando_options):
        super().verify(world, player_name, plando_options)
        if not any(self.value.values()):
            raise OptionError(f"{self.display_name} must assign a positive weight to at least one category.")


@dataclass
class SevenDaysToDieOptions(PerGameCommonOptions):
    level_checks: LevelChecks
    quest_goal_tier: QuestGoalTier
    include_advanced_gathering_challenges: IncludeAdvancedGatheringChallenges
    include_hunter_challenges: IncludeHunterChallenges
    include_zombie_kill_challenges: IncludeZombieKillChallenges
    survival_check_item_weights: SurvivalCheckItemWeights
    death_link: DeathLink