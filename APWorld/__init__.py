from worlds.LauncherComponents import Component, components, Type, launch, icon_paths

from .world import SevenDaysToDieWorld


icon_paths["7 Days To Die Client"] = f"ap:{__name__}/Archi-mama.png"


def launch_client(*args):
    from .client import launch as client_main

    launch(
        client_main,
        name="7 Days To Die Client",
        args=args,
    )


components.append(
    Component(
        "7 Days To Die Client",
        func=launch_client,
        component_type=Type.CLIENT,
        icon="7 Days To Die Client",
    )
)