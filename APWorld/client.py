import asyncio
import multiprocessing
import time

import Utils
from Utils import async_start
from NetUtils import ClientStatus, NetworkItem
from worlds.AutoWorld import World
from CommonClient import (
    CommonContext,
    ClientCommandProcessor,
    server_loop,
    get_base_parser,
    logger,
    gui_enabled,
)
from .items import ITEM_NAME_TO_ID
from .locations import (
    LEVEL_MILESTONE_ITEM_NAMES,
    LEVEL_MILESTONE_LOCATION_IDS,
    LEVEL_MILESTONE_THRESHOLDS,
    has_completed_quest_tier,
)

# Derived from items.py's ITEM_NAME_TO_ID (the single authoritative item/ID
# table) rather than a separate hand-maintained mapping, so this can never
# go stale again as new items are added there.
ITEM_ID_TO_NAME = {item_id: name for name, item_id in ITEM_NAME_TO_ID.items()}



class SevenDaysToDieCommandProcessor(ClientCommandProcessor):
    def _cmd_deathlink(self):
        """Toggle DeathLink for the current session."""
        if not isinstance(self.ctx, SevenDaysToDieContext):
            return

        self.ctx.death_link_option = not self.ctx.death_link_option

        state = "enabled" if self.ctx.death_link_option else "disabled"
        logger.info(f"DeathLink {state}.")

        async_start(self.ctx.send_death_link_toggle(), name="Update DeathLink")


class SevenDaysToDieContext(CommonContext):
    game = "7 Days To Die"
    command_processor = SevenDaysToDieCommandProcessor
    tags = CommonContext.tags | {"DeathLink"}
    items_handling = 7
    want_slot_data = True
    pending_locations = set()
    pending_quests = set()
    player_spawned = False
    pending_items = []
    sent_item_indices = (
        set()
    )  # Track which local delivery IDs were successfully sent to the game

    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.player_spawned = False
        self.pending_items = []
        self.sent_item_indices = set()
        self.game_writer = None
        self.item_delivery_lock = asyncio.Lock()
        self.level_checks = 100
        self.quest_goal_tier = 5
        self.death_link_option = True
        self.ap_session_id = None
        self.active_game_save_id = None
        self.game_save_ready = asyncio.Event()

    async def server_auth(self, password_requested: bool = False):
        if password_requested and not self.password:
            await super().server_auth(password_requested)

        await self.get_username()
        await self.send_connect()

    async def send_msgs(self, msgs):
        await super().send_msgs(msgs)

    def on_deathlink(self, data):
        super().on_deathlink(data)

        if hasattr(self, "game_writer") and self.game_writer:
            self.game_writer.write(b"DEATHLINK\n")

            asyncio.create_task(self.game_writer.drain())

    def make_gui(self):
        from kvui import GameManager

        class SevenDaysManager(GameManager):
            base_title = "7 Days To Die Client"

        return SevenDaysManager

    def get_location_id(self, location_name):
        try:
            lookup = self.location_names[self.game]

        except KeyError:
            logger.error("[7 Days To Die] Location datapackage is not loaded.")
            return None

        for location_id, name in lookup.items():
            if name == location_name:
                return location_id

        logger.warning("[7 Days To Die] Could not find AP location: " + location_name)

        return None

    async def flush_pending_locations(self):

        if not self.pending_locations:
            return

        if not self.server:
            return

        locations = tuple(sorted(self.pending_locations))

        await self.send_msgs(
            [
                {
                    "cmd": "LocationChecks",
                    "locations": locations,
                }
            ]
        )

        self.checked_locations.update(locations)

        self.missing_locations.difference_update(locations)

        self.pending_locations.clear()

        for location_id in locations:
            await self.send_outgoing_check_tooltip(location_id)

    async def flush_pending_quests(self):

        if not self.pending_quests:
            await self.update_goal_status()
            return

        if not self.server:
            logger.info("[7 Days To Die] Cannot flush quests: not connected to server.")
            return
        quests = tuple(sorted(self.pending_quests))

        logger.info("[7 Days To Die] Sending queued quest locations: " + str(quests))

        await self.send_msgs(
            [
                {
                    "cmd": "LocationChecks",
                    "locations": quests,
                }
            ]
        )

        self.checked_locations.update(quests)

        self.missing_locations.difference_update(quests)

        self.pending_quests.clear()

        for location_id in quests:
            await self.send_outgoing_check_tooltip(location_id)

        await self.update_goal_status()

    async def update_goal_status(self):
        if self.finished_game or not self.server:
            return

        if not has_completed_quest_tier(
            self.checked_locations,
            self.quest_goal_tier,
        ):
            return

        logger.info(
            "[7 Days To Die] Completed all quest checks for goal tier "
            + str(self.quest_goal_tier)
            + "; reporting goal completion."
        )
        self.finished_game = True
        await self.send_msgs(
            [{"cmd": "StatusUpdate", "status": ClientStatus.CLIENT_GOAL}]
        )

    async def send_outgoing_check_tooltip(self, location_id):
        if location_id in LEVEL_MILESTONE_LOCATION_IDS.values():
            return

        location_name = self.location_names[self.game].get(location_id, str(location_id))
        network_item = self.locations_info.get(location_id)

        if network_item is None:
            message = f"Archipelago sent: {location_name}"
        else:
            item_name = self.item_names.lookup_in_slot(
                network_item.item, network_item.player
            )
            recipient_name = self.player_names[network_item.player]
            message = f"Sent {item_name} to {recipient_name}"

        if not self.game_writer:
            return

        try:
            self.game_writer.write(f"OUTGOING_CHECK_TOOLTIP:{message}\n".encode())
            await self.game_writer.drain()
        except Exception as ex:
            logger.warning(
                f"[7 Days To Die] Failed to send outgoing check tooltip: {ex}"
            )

    async def send_level_checks_config(self):
        if not self.game_writer:
            return

        try:
            self.game_writer.write(
                f"CONFIG_LEVEL_CHECKS:{self.level_checks}\n".encode()
            )

            await self.game_writer.drain()

        except Exception as ex:
            logger.warning(
                f"[7 Days To Die] Failed to send level_checks config: {ex}"
            )

    async def send_death_link_config(self):
        if not self.game_writer:
            return

        try:
            self.game_writer.write(
                f"CONFIG_DEATH_LINK:{1 if self.death_link_option else 0}\n".encode()
            )

            await self.game_writer.drain()

        except Exception as ex:
            logger.warning(
                f"[7 Days To Die] Failed to send death_link config: {ex}"
            )

    async def send_death_link_toggle(self):
        # Distinct from CONFIG_DEATH_LINK: always applied by the mod, even
        # after the initial slot-data configuration has already landed.
        if not self.game_writer:
            return

        try:
            self.game_writer.write(
                f"SET_DEATH_LINK:{1 if self.death_link_option else 0}\n".encode()
            )

            await self.game_writer.drain()

        except Exception as ex:
            logger.warning(
                f"[7 Days To Die] Failed to send death_link toggle: {ex}"
            )

    async def send_ap_session_id(self):
        if not self.game_writer or not self.ap_session_id:
            return

        try:
            self.game_writer.write(
                f"AP_SESSION_ID:{self.ap_session_id}\n".encode()
            )

            await self.game_writer.drain()

        except Exception as ex:
            logger.warning(
                f"[7 Days To Die] Failed to send AP session ID: {ex}"
            )

    async def send_game_tooltip(self, message):
        if not self.game_writer:
            return

        try:
            self.game_writer.write(f"GAME_TOOLTIP:{message}\n".encode())
            await self.game_writer.drain()
        except Exception as ex:
            logger.warning(
                f"[7 Days To Die] Failed to send game tooltip: {ex}"
            )

    async def request_item_sync(self):
        if not self.server or not self.server.socket.open or self.server.socket.closed:
            logger.warning(
                "[7 Days To Die] Cannot request item Sync: Archipelago connection is unavailable."
            )
            return

        await self.send_msgs([{"cmd": "Sync"}])

    async def handle_game_save_id(self, save_id):
        save_id = save_id.strip()

        if not save_id:
            logger.warning("[7 Days To Die] Game sent an empty save ID.")
            return

        async with self.item_delivery_lock:
            save_changed = self.active_game_save_id != save_id

            if save_changed:
                self.active_game_save_id = save_id
                self.sent_item_indices.clear()
                self.pending_items.clear()
                self.player_spawned = False

            self.game_save_ready.set()

        await self.request_item_sync()

    async def handle_game_message(self, message):

        if message.startswith("GAME_LEVEL:"):

            try:
                level = int(message.split(":", 1)[1])

            except (ValueError, IndexError):
                logger.warning("[7 Days To Die] Invalid level message: " + message)
                return

            await self.handle_level(level)

        elif message.startswith("GAME_QUEST_COMPLETE:"):

            tier = message.split(":", 1)[1]

            await self.handle_quest_completion(tier)

        elif message.startswith("GAME_CHALLENGE_COMPLETE:"):

            challenge_name = message.split(":", 1)[1]

            await self.handle_challenge_completion(challenge_name)

        elif message.startswith("GAME_DEATH:"):

            player_name = self.player_names[self.slot]

            if self.server:

                await self.send_msgs(
                    [
                        {
                            "cmd": "Bounce",
                            "tags": ["DeathLink"],
                            "data": {
                                "time": time.time(),
                                "source": player_name,
                                "cause": player_name + " was consumed by Big Momma.",
                            },
                        }
                    ]
                )

    async def handle_level(self, level):

        if level < 1:
            return

        locations_to_check = set()
        location_names = []

        for check_level in range(1, level + 1):

            location_name = f"Reach Level {check_level}"

            location_id = self.get_location_id(location_name)

            if location_id is None:
                continue

            if location_id in self.checked_locations:
                continue

            if self.server and location_id not in self.missing_locations:
                continue

            self.pending_locations.add(location_id)

            location_names.append(location_name)

        for threshold in LEVEL_MILESTONE_THRESHOLDS:
            if self.level_checks <= threshold or level < threshold:
                continue

            location_name = f"Reach Level Milestone {threshold}"
            location_id = self.get_location_id(location_name)
            if location_id is None:
                continue
            if location_id in self.checked_locations:
                continue
            if self.server and location_id not in self.missing_locations:
                continue

            self.pending_locations.add(location_id)
            location_names.append(location_name)

        if not self.pending_locations:
            return

        await self.flush_pending_locations()

    async def handle_quest_completion(self, tier):

        logger.info("[7 Days To Die] Searching next location for " + tier)

        for number in range(1, 11):

            location_name = tier.replace("tier", "Tier ") + f" Quest {number}"

            location_id = self.get_location_id(location_name)

            if location_id is None:
                continue

            if location_id in self.checked_locations:
                continue

            if location_id not in self.missing_locations:
                continue

            logger.info("[7 Days To Die] Checking quest location: " + location_name)

            self.pending_quests.add(location_id)

            logger.info(
                "[7 Days To Die] Queued quest completion: "
                + location_name
                + " | Queue: "
                + str(self.pending_quests)
            )

            if self.server:
                await self.flush_pending_quests()

            return

    async def handle_challenge_completion(self, challenge_name):

        location_name = f"Challenge: {challenge_name}"

        location_id = self.get_location_id(location_name)

        if location_id is None:
            logger.warning("[7 Days To Die] Unknown challenge location: " + location_name)
            return

        if location_id in self.checked_locations:
            return

        if location_id not in self.missing_locations:
            return

        self.pending_locations.add(location_id)

        await self.flush_pending_locations()

    def on_package(self, cmd, args):

        super().on_package(cmd, args)

        if cmd == "RoomInfo":

            self.seed_name = args["seed_name"]
            logger.info("[7 Days To Die] Connected to Archipelago room.")

        elif cmd == "Connected":

            logger.info(
                "[7 Days To Die] Successfully connected " f"to slot {self.slot}."
            )

            slot_data = args.get("slot_data") or {}
            self.level_checks = slot_data.get("level_checks", self.level_checks)
            self.quest_goal_tier = slot_data.get(
                "quest_goal_tier",
                self.quest_goal_tier,
            )
            self.death_link_option = slot_data.get("death_link", self.death_link_option)
            self.ap_session_id = f"{self.seed_name}|{args['team']}|{args['slot']}"

            if self.server_locations:
                asyncio.create_task(
                    self.send_msgs(
                        [
                            {
                                "cmd": "LocationScouts",
                                "locations": sorted(self.server_locations),
                            }
                        ]
                    )
                )

            asyncio.create_task(self.flush_pending_locations())
            asyncio.create_task(self.flush_pending_quests())
            asyncio.create_task(self.send_level_checks_config())
            asyncio.create_task(self.send_death_link_config())
            asyncio.create_task(self.send_ap_session_id())
            if self.game_save_ready.is_set():
                asyncio.create_task(self.request_item_sync())

        elif cmd == "RoomUpdate":
            asyncio.create_task(self.update_goal_status())

        elif cmd == "ReceivedItems":

            if not self.game_save_ready.is_set():
                return

            if not self.game_writer:
                logger.warning(
                    "[7 Days To Die] Received items but game not connected yet; queueing for later delivery."
                )
                asyncio.create_task(self.deliver_received_items(args))
                return

            asyncio.create_task(self.deliver_received_items(args))

    async def deliver_received_items(self, args):
        async with self.item_delivery_lock:
            try:
                start_index = args.get("index", 0)
                items = args.get("items", [])
                pending_delivery_ids = {delivery_id for delivery_id, _ in self.pending_items}

                for offset, item in enumerate(items):
                    item_id = NetworkItem(*item).item

                    item_name = ITEM_ID_TO_NAME.get(item_id)

                    if item_name is None:
                        logger.warning(f"[7 Days To Die] Unknown item ID: {item_id}")
                        continue

                    delivery_id = start_index + offset
                    sent_before = delivery_id in self.sent_item_indices

                    if sent_before or delivery_id in pending_delivery_ids:
                        continue

                    if not self.player_spawned or not self.game_writer:
                        self.pending_items.append((delivery_id, item_name))
                        pending_delivery_ids.add(delivery_id)
                        continue

                    try:
                        self.game_writer.write(f"ITEM:{delivery_id}|{item_name}\n".encode())

                        await self.game_writer.drain()

                        self.sent_item_indices.add(delivery_id)
                        if item_name not in LEVEL_MILESTONE_ITEM_NAMES.values():
                            await self.send_game_tooltip(
                                f"Archipelago received '{item_name}'"
                            )
                        pending_delivery_ids.discard(delivery_id)

                    except Exception as ex:
                        logger.warning(
                            f"[7 Days To Die] Failed to deliver "
                            f"AP item {delivery_id}: {ex}"
                        )

                        self.pending_items.append((delivery_id, item_name))
                        pending_delivery_ids.add(delivery_id)

            except Exception as ex:
                logger.error(f"[7 Days To Die] Error processing ReceivedItems: {ex}")


async def game_message_loop(ctx):

    async def handle_game_connection(reader, writer):

        peer = writer.get_extra_info("peername")
        ctx.game_writer = writer
        ctx.game_save_ready.clear()

        try:
            while True:

                data = await reader.readline()

                if not data:
                    logger.info("[7 Days To Die] Game disconnected.")
                    break

                message = data.decode("utf-8", errors="replace").strip()

                if not message:
                    continue

                if message.startswith("GAME_SAVE_ID:"):
                    await ctx.handle_game_save_id(message.split(":", 1)[1])

                elif message == "GAME_HELLO":

                    logger.info("Successfully connected to game.")

                    writer.write(b"CLIENT_HELLO\n")
                    await writer.drain()

                    writer.write(b"REQUEST_LEVEL\n")
                    await writer.drain()

                    writer.write(f"CONFIG_LEVEL_CHECKS:{ctx.level_checks}\n".encode())
                    await writer.drain()

                    writer.write(
                        f"CONFIG_DEATH_LINK:{1 if ctx.death_link_option else 0}\n".encode()
                    )
                    await writer.drain()

                    if ctx.ap_session_id:
                        writer.write(
                            f"AP_SESSION_ID:{ctx.ap_session_id}\n".encode()
                        )
                        await writer.drain()

                elif message == "GAME_STATUS:READY":
                    pass

                elif (
                    message.startswith("GAME_LEVEL:")
                    or message.startswith("GAME_QUEST_COMPLETE:")
                    or message.startswith("GAME_DEATH:")
                    or message.startswith("GAME_CHALLENGE_COMPLETE:")
                ):
                    if message.startswith("GAME_LEVEL:") and not ctx.player_spawned:
                        ctx.player_spawned = True

                        if ctx.pending_items:
                            remaining = []

                            for delivery_id, item_name in ctx.pending_items:
                                if delivery_id in ctx.sent_item_indices:
                                    continue

                                try:
                                    writer.write(
                                        f"ITEM:{delivery_id}|{item_name}\n".encode()
                                    )

                                    await writer.drain()

                                    ctx.sent_item_indices.add(delivery_id)
                                    if item_name not in LEVEL_MILESTONE_ITEM_NAMES.values():
                                        await ctx.send_game_tooltip(
                                            f"Archipelago received '{item_name}'"
                                        )

                                except Exception as ex:
                                    logger.warning(
                                        f"[7 Days To Die] Buffered AP item "
                                        f"{delivery_id} failed to send: {ex}"
                                    )

                                    remaining.append((delivery_id, item_name))

                            ctx.pending_items = remaining

                    await ctx.handle_game_message(message)

                else:
                    if not message.startswith("REQUEST_"):
                        logger.info("[7 Days To Die] Game says: " + message)

        except asyncio.CancelledError:
            raise

        except Exception as ex:
            logger.error("[7 Days To Die] Game bridge error: " + str(ex))

        finally:

            try:
                writer.close()
                await writer.wait_closed()

            except Exception:
                pass

            logger.info("[7 Days To Die] Game connection closed.")

    server = await asyncio.start_server(handle_game_connection, "127.0.0.1", 38291)

    try:
        async with server:
            await server.serve_forever()

    except asyncio.CancelledError:
        pass

    finally:
        server.close()
        await server.wait_closed()


async def main():

    multiprocessing.freeze_support()

    parser = get_base_parser()

    args = parser.parse_args()

    logger.info("Creating 7 Days To Die client...")
    logger.info("[Archipelago] DeathLink can be toggled at any time with /deathlink.")

    ctx = SevenDaysToDieContext(args.connect, args.password)

    ctx.server_task = asyncio.create_task(
        server_loop(ctx), name="7 Days To Die Server Loop"
    )

    ctx.game_bridge_task = asyncio.create_task(
        game_message_loop(ctx), name="7 Days To Die Game Bridge"
    )

    if gui_enabled:

        ctx.run_gui()

    else:
        ctx.run_cli()

    await ctx.exit_event.wait()

    ctx.server_address = None

    ctx.game_bridge_task.cancel()

    try:

        await ctx.game_bridge_task

    except asyncio.CancelledError:

        pass

    await ctx.shutdown()


def launch():

    Utils.init_logging("SevenDaysClient")

    asyncio.run(main())


if __name__ == "__main__":

    launch()
