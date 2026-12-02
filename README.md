# Weather Surfaces

Client plugin for Space Engineers that builds up a layer of snow or dust on grids, characters, held tools and terrain. It collects on the sides the falling material is driven into, stays after the storm, fades over time, and keeps the inside of sealed rooms clear.

This is an early test build. The storm is driven by hand from a pop-up menu (Ctrl+W) or chat commands; wind can optionally follow the game's weather.

## How it works

- Nothing about a block is changed. The layer is blended in the surface's shader, after its normal texture, skin and paint colour have been resolved. With nothing built up the result is the vanilla image.
- The game's shader files are never edited. The plugin writes patched copies of three game shader files (`PixelUtilsMaterials.hlsli` for blocks, characters and tools; `TriplanarSampling.hlsli` for terrain; `Transparent\OIT\Globals.hlsli` for glass panes) plus its own `Overlay.hlsli` to `%AppData%\SpaceEngineers\WeatherSurfaces\ShaderOverride` and adds that folder to the shader compiler's include search.
- Glass panes are drawn in the game's transparent pass, already lit and blended, so the layer is lit there with the pane's own ambient, sun and shadow terms and the pane is made opaque where it is covered. All transparent materials share that pass with identical defines, so the plugin adds one define (`WS_GLASS`) when the game compiles the glass material; holograms, shields, particles and decals are not touched. A window pane shows whichever of its two sides has more on it, so from indoors you see the back of the layer on the outside of the window, dimmed. That applies only to real panes: the plugin marks the cells of window blocks and cockpit canopies (by block name: `Window`, `Cockpit`, `Canopy`) in each grid's map. Glass on the room side of any other block, such as a ceiling light's diffuser or the inner window of an inset terrarium, has the block's own insides behind it, so only the side it faces counts.
- Before a new override goes live it is compiled against the game's material shaders. That takes around 25 seconds because terrain shaders are slow to compile, so it runs in the background; the game keeps what it had until the check passes. If the check fails, the override is left out.
- A shader reload makes the game's render thread recompile every shader it has, which froze the game for about 20 seconds the first time a terrain-enabled overlay went live. So after the check passes, the plugin compiles the game's in-use shaders through the game's own compiler on background threads, which fills the game's shader cache, and only then asks for the reload. If any of those fail to compile, the previous override is put back and no reload happens. The compiled results are also held in memory for about 20 seconds and handed straight back when the reload asks for them, because even a fully cached reload otherwise spends about 5 seconds re-reading and re-checking 400 shaders.
- Material type, up direction and the camera offset are written into unused padding of the game's per-frame constants.
- Everything else goes through the plugin's own constant buffer (slot b12) and 3D texture (slot t40), bound at the start of each geometry pass.

### The model

One vector drives where material lands, the flow: the velocity of the particles as seen from the surface.

```
flow = wind velocity + fall velocity - the object's own velocity
```

- **Build-up is remembered per object, not per block.** Each tracked object has six amounts, one for each side of its own frame. A side gains while the flow drives into it and every side loses at the fade rate all the time. Turn an object around and the old windward side drains while the new one fills.
- **Tracked objects** are the six grids nearest the camera and your own character. Each gets its own record and its own velocity, so a ship flying past a station collects on its nose while the station collects on its windward wall.
- **The ground** has one record of its own. Terrain, grids beyond the tracked six, and loose objects use it.
- **Sealed rooms.** For each tracked grid the plugin floods inwards from outside through every gap air could pass, using the game's own block airtightness rules. Cells the flood cannot reach are sealed. The shader follows the direction each surface faces and asks the map in two places, just off the surface and just inside the next cell along; the surface is open if either is. That separates the inside face of a wall from its outside face, and it also works for a slanted window pane that crosses the middle of its own (solid) cell. This needs no air vents and no oxygen setting. Maps are refreshed every few seconds, so an opened door is noticed after a moment.
- **Rooms fill and clear gradually.** Each cell holds a share, 0 to 1, of its grid's build-up. An open cell's share rises at the build rate while the storm delivers; a sealed cell's falls at the fade rate. Open an airlock and it fills from where it was; close it and it clears. The share scales the amount before the patches are worked out, so the layer grows and shrinks rather than fading in or switching on.
- **In the shader** a pixel finds the tracked object whose box contains it, blends that object's six amounts by the way the surface faces, scales by the cell's share, and grows patches from that amount. A character's record applies only to the character's own (skinned) mesh, not to the floor and walls inside its box.

### Rain (first pass)

Rain is the third material. Nothing piles up; a surface gets wet (darker where the material soaks, shinier everywhere) and water beads and runs on it. The amount comes from the same per-object records as snow. The motion is driven by one vector per surface, the slide: gravity's pull along the surface plus the drag of the air moving across it, using that object's own flow. A level surface in still air has no slide, so its drops sit still; a wall has them running straight down; a ship's windscreen at speed has the air pushing them back and up. Drops are worked out afresh each frame from position and the game's clock, in the object's own frame so they stay put on a moving ship. On glass they are drawn as small bright lenses; they do not bend the view through them yet.

### Fall speed

With `AUTO` on, the fall speed is the material's usual terminal speed on Earth (snow 1.5 m/s, dust 0.5, rain 7) times the square root of gravity over air density at the camera. Together with the wind direction and speed this gives the flow for a place without any hand-set numbers.

## Menu

Ctrl+W opens and closes the menu while you are in a world. It sits to the right with no background fade, so changes show in the world as you drag. Right-click a slider to restore its default. Values are remembered in `%AppData%\SpaceEngineers\WeatherSurfaces\settings.txt`.

- **Storm:** intensity, material, build time, fade time.
- **Wind:** direction (0 to 360 degrees) and speed, each with an AUTO switch that locks the slider and takes the value from the game's weather; fall speed; FROM VIEW sets the direction from where you are looking.
- **Surfaces:** scatter, sealed rooms on/off, terrain on/off, debug view.
- **Buttons:** Fill and Clear set everything to fully covered or bare at once; Shaders rebuilds the overlay; Hot reload swaps in the newest DLL.

AUTO is a stand-in for now: direction is the way the game's current storm is travelling, and speed rises with its strength. Outside any weather the hand-set direction is kept with a light breeze.

`Debug view` paints the sealed-room test instead of the layer: red sealed, green open, blue outside any mapped grid.

## Commands

| Command | Effect |
|---|---|
| `/ws 0.6` or `/ws intensity 0.6` | Storm intensity, 0 to 1 |
| `/ws off` | Stop the storm; what has built up fades |
| `/ws fill`, `/ws clear` | Set everything fully covered, or bare |
| `/ws snow`, `/ws dust`, `/ws rain` | Material |
| `/ws fall auto` | Fall speed from the material, gravity and air density |
| `/ws wind` | Wind blows the way you are looking |
| `/ws wind 90`, `/ws wind auto`, `/ws wind calm` | Heading in degrees, automatic, or zero speed |
| `/ws speed 8`, `/ws speed auto` | Wind speed in m/s, or automatic |
| `/ws fall 1.5`, `/ws build 30`, `/ws fade 120` | Fall speed, build time, fade time |
| `/ws scatter 0.3`, `/ws probe 0.6` | Speck amount; sealed-room probe distance in cells |
| `/ws shelter on`, `/ws shelter off` | Sealed-room test, and its status |
| `/ws terrain on`, `/ws terrain off` | Terrain collects or not |
| `/ws debug` | Toggle the debug view |
| `/ws menu` | Open or close the menu |
| `/ws reload` | Rebuild the shader override and reload the game's shaders |
| `/ws hotreload` | Swap in the newest built DLL without restarting |
| `/ws status` | Current values and whether each part is active |

## Hot reload

Same arrangement as Realistic Sound Plus. Pulsar loads `plugin.dll`, which holds only a small bootstrap (`HotReloadBootstrap.cs`). The bootstrap loads the real plugin from `%AppData%\SpaceEngineers\WeatherSurfaces\bin\WeatherSurfaces.Logic.dll`, read into memory so the file is never locked.

1. Build while the game is running. The build overwrites the logic copy; the game shows "new build ready".
2. Type `/ws hotreload`, or press `Hot reload` in the menu.

The menu's title line shows the build time and load number of the copy that is running. If the overlay shader changed, the new one is checked in the background and the game's shaders are reloaded when it passes; a chat line says when it is live. Build-up records are not kept across a hot reload. Only a change to `HotReloadBootstrap.cs` needs a game restart.

To tune the shader alone, copy `Shaders\Overlay.hlsli` to `%AppData%\SpaceEngineers\WeatherSurfaces\Overlay.dev.hlsli`, edit it, and run `/ws reload`. While that file exists it is used instead of the built-in one, so delete it when done.

## Diagnostics

Everything goes to the normal game log (`%AppData%\SpaceEngineers\SpaceEngineers_*.log`) with the `[WeatherSurfaces]` tag.

- The plugin keeps a short in-memory list of the last things it did: menu clicks, commands, shader steps, mapping passes. It is only written out when something goes wrong.
- If the gap between two game updates is longer than 1.5 seconds, the gap and that list are logged once the game is moving again.
- If the game thread has been stuck for 5 seconds, a watchdog logs what that thread is doing at that moment, so a hard hang still leaves an answer in the log.
- After a hot reload the bootstrap's own hang recorder is also armed for a minute and writes `hotreload-hang-*.txt` in `%AppData%\SpaceEngineers\WeatherSurfaces`.

## Build and check

```powershell
dotnet build "D:\Projects\Space Engineers Stuff\Plugins\Weather Surfaces\WeatherSurfaces.csproj"
```

The build copies the logic DLL to the hot-reload folder, and `plugin.dll`, `plugin.xml` and `manifest.xml` to `C:\Users\Pete\Desktop\pulsar\Legacy\Local\WeatherSurfaces`. Pulsar only finds a plugin in a subfolder of `Local` when the DLL is named `plugin.dll` or the same as the folder. A newly added plugin is enabled from Pulsar's `Add plugin` list (search `Weather`).

```powershell
powershell -ExecutionPolicy Bypass -File "D:\Projects\Space Engineers Stuff\Plugins\Weather Surfaces\tools\check.ps1"
```

```powershell
powershell -ExecutionPolicy Bypass -File "D:\Projects\Space Engineers Stuff\Plugins\Weather Surfaces\tools\hotreload-check.ps1"
```

Both run without the game. `check.ps1` compiles the override against the installed game's block, character and terrain shaders, reads the plugin's buffer layout back out of the compiled shader and compares it with what the plugin writes, applies every game patch, and tests the sealed-room flood, the position maths and the build-up rules. `hotreload-check.ps1` starts the bootstrap, reloads twice and checks the game patches always belong to the newest copy. Run both after a game update.

## Known limits of this build

- Build-up is not saved. It is lost on a hot reload, a world reload or a restart.
- The ground has a single record for wherever the camera is, so it travels with you. A coarse map of the planet surface is the planned replacement.
- Terrain collects only on the planet the camera is on, and on all of it at once. Other planets, moons and asteroids are left alone.
- A reload of the game's shaders happens only when the overlay shader itself has changed, about 40 seconds after the hot reload. It may still pause the game briefly; the stall logger records how long.
- Six sides per object: a long ship's nose and tail share one "front" value, and a character's arms share the torso's.
- Only your own character has a record. Other players use the ground's, or the grid's they stand on.
- At most six grids are tracked. Others use the ground record and have no sealed-room map.
- An opened room fills evenly throughout. A hangar with its door open ends up like open ground; there is no fall-off with depth into the room.
- Held tools are not part of the character's skinned mesh, so they use the record of the grid or ground they are over, not the character's.
- Terrain inside a sealed room is kept clear only where a grid's map covers it, and the flood ignores terrain, so a room closed off by rock counts as open.
- Tracked boxes follow their grids using the game thread's position, so on a fast-moving ship their edges can lag by a frame.
- Grids larger than 192 cells along an axis are mapped in a window around the camera.
- The pattern is fixed in the world, so it slides across a moving ship.
- On glass the layer is lit by a simpler path than on blocks (no local lights, no ambient occlusion), so its brightness can differ a little from snow on the frame beside it, most of all at night or under lamps.
- Where two covered panes overlap on screen, the game's order-independent blending decides the mix rather than strict front-to-back order.
- Which blocks count as see-through panes is decided by name. A modded window whose name has none of `Window`, `Cockpit` or `Canopy` collects on its outside but shows nothing from indoors; a thick block with one of those words in its name may show outside snow on its room-side glass.
- The map has one value per grid cell, so it cannot tell a block's inner details from its outer ones. Parts inside a block that sits in the hull (a cockpit's dashboard under its canopy, for example) can collect as if they were outside.
- Reflections do not show the layer.
