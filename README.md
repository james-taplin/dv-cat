# DV CAT

DV CAT is a companion cat mod for Derail Valley. Feed a street cat a parcel of Rabbit Meat to adopt it. It keeps its coat, follows you around the railway and can ride in the cab. Use the communications radio to call, place or release your cat. A call also reaches a saved cat in a loco across the map. Adoption and petting use desktop controls.

## Source and status

This repository holds the managed source for **1.2.0**. The game, third-party mod assemblies and cat asset bundles are outside this repository. The installable ZIP is on the [releases page](https://github.com/james-taplin/dv-cat/releases) and [Nexus Mods](https://www.nexusmods.com/derailvalley/mods/1855). The compiled DLL needs the mod's runtime assets to run in-game. The build recorded 333 passing offline checks. In-game verification of the latest changes is pending.

## Compile the managed DLL

Use Windows, the .NET SDK and the .NET Framework 4.8 targeting pack. Install Derail Valley, Unity Mod Manager 0.27.3 or later, and Custom Item Mod 0.2.0 or later. The project references assemblies from your local installation. Set the disk path to your Derail Valley directory when building.

~~~powershell
dotnet build .\DVCat.csproj -c Release '-p:DVRoot=C:\Path to\Derail Valley'
~~~

The command builds DVCat.dll under bin/DVCat/Release/net48/. It does not create an installable mod ZIP. Info.json describes the Unity Mod Manager entry point and dependencies.

## License and credits

James Taplin's original work is licensed under MIT. Altfuture made the original Derail Valley cats. See [LICENSE.txt](LICENSE.txt) for scope and [CREDITS.txt](CREDITS.txt) for the original cat and mod dependency credits. Redistribution permission for the Altfuture-derived assets used by the installable mod remains unclear.
