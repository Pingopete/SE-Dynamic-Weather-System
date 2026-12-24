# Weather Surfaces

Client plugin for Space Engineers that builds up a layer of snow or dust on grids, characters, held tools and terrain. It collects on the sides the falling material is driven into, stays after the storm, fades over time, and keeps the inside of sealed rooms clear.

This is an early test build. The storm is driven by hand from a pop-up menu (Alt+W) or chat commands; wind can optionally follow the game's weather.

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

- **Build-up is remembered per object, not per block.** Each tracked object has six amounts, one for each side of its own frame, for each of water, snow and dust. A side gains while the flow drives into it and every side loses at the fade rate all the time. Turn an object around and the old windward side drains while the new one fills.
- **Wet, snow and dust are kept side by side.** Each builds up from its own fall, at its own fall speed, and goes in its own time, whichever of them is falling now. So snow on a ship is still snow when it turns to rain. Rain that lands on a side takes the snow off it twice as fast as it would wet it, and dust as fast (`Washed off by rain` scales both); what runs on over the other sides takes it off them a tenth as fast as off the wettest. Snow that melts above freezing leaves what is under it wet; in the cold, and in thin air, it goes without. What each of them does is one entry in the table in `Materials.cs`.
- **Tracked objects** are the six grids nearest the camera and your own character. Each gets its own record and its own velocity, so a ship flying past a station collects on its nose while the station collects on its windward wall.
- **The ground** is kept for the whole planet, whether you are there or not: how wet each place is, how much snow and how much dust lies on it (`GroundRecord.cs`, 512 by 256 cells, 740 m wide on a 60 km planet). Round you it is kept in finer cells as well, 184 m wide for 12 km and 46 m for 3 km to every side on such a planet, so that the track of a shower has a sharp edge where you stand (`GroundRecord.Near.cs`). What happens to the fine cells is carried up to the coarse ones at once, and those are what stays when you leave. Rain, snow and dust fall on it as the weather has them there; snow melts, wet ground dries, dust blows off, and rain washes both away. It has a worker of its own, so weather set by hand wets the ground round you with the weather model off. All terrain is drawn from it, at any distance and from orbit.
- **Dust in the air** (the new weather's: `DustAir.cs`, `Shaders/DustAir.hlsl`). Where the weather lifts dust off loose, dry ground (its dust: the survey's loose ground, how wet and frozen it is, the wind near the ground, and how thin the air is), it is drawn as a haze, thick at the ground and thinning upwards, and standing higher the thicker it is: inside a storm you see a few hundred metres, and from far off or from above it is a tan wall or a low brown layer over the desert. Near you, in the gusts, sheets of dust stream along the ground. It is lit by the sun as far as the light gets down through the dust, which turns it orange, and at sunset a deep red-brown. Its sliders are on the PRECIPITATION page under DUST, laid out from the material table (`MaterialRows.cs`). With `Dust in the air` at 0, or no dust within reach, nothing of it is drawn and the picture is as it was, to the last bit. The dust where you are also comes onto you and the things round you, as dust made to fall by hand does, and a strong wind takes it off again.
- **Grids beyond the tracked six, and loose objects,** use one record worked out for where the camera is.
- **Sealed rooms.** For each tracked grid the plugin floods inwards from outside through every gap air could pass, using the game's own block airtightness rules. Cells the flood cannot reach are sealed. The shader follows the direction each surface faces and asks the map in two places, just off the surface and just inside the next cell along; the surface is open if either is. That separates the inside face of a wall from its outside face, and it also works for a slanted window pane that crosses the middle of its own (solid) cell. This needs no air vents and no oxygen setting. Maps are refreshed every few seconds, so an opened door is noticed after a moment.
- **Rooms fill and clear gradually.** Each cell holds a share, 0 to 1, of its grid's build-up. An open cell's share rises at the build rate while the storm delivers; a sealed cell's falls at the fade rate. Open an airlock and it fills from where it was; close it and it clears. The share scales the amount before the patches are worked out, so the layer grows and shrinks rather than fading in or switching on.
- **In the shader** a pixel finds the tracked object whose box contains it, blends that object's six amounts of each by the way the surface faces, scales by the cell's share, and draws the surface in two parts: first what water does to it (darker, shinier, with drops), then the snow and dust over that, in patches grown from their amount. Where nothing but rain is about, the second part is not run and the first is what it always was. A character's record applies only to the character's own (skinned) mesh, not to the floor and walls inside its box.

### The ground of the planet

`Survey.cs` reads what the whole planet's ground is like, as weather feels it, on a map of 512 by 256 cells: real height over the low ground, steepness and which way the slope faces, and for each surface how it heats, how much water it gives the air, how rough it is, how much loose dust lies on it, how bright it is, how much of it is frozen and how much stands under trees. These are numbers from 0 to 1, not classes, and a cell reads five spots, so it can be part rock and part meadow. The weather model is made from it.

What a surface is taken to be is decided in this order: a file of yours for that planet; the words in the surface's own name (whole words, so "old" is not found in Gold or Mold, and muddy ice is ice); what the planet's maker has growing on it; the game's own type label, only as a last resort; and failing all of that something middling. A planet never seen before has a coarse answer at once and the full one some half a minute later. The menu's status and `/ws planet` say how it stands, and when it is done the game log lists every surface, what it was taken for, why, and its numbers.

If a surface is taken for the wrong thing, write a small text file `ground-<planet>.txt` in `%AppData%\SpaceEngineers\WeatherSurfaces`. `ground-overrides-example.txt` beside this file shows how.

`tools\survey-list.ps1` prints the same list for every stock planet and the installed modded ones without the game, from their own files, and draws the maps.

`SunPath.cs` holds the way the sun goes over the world, read from the game's own sun: the line it goes round (so where the poles and the equator are), the length of the day, where the sun stands at any time of the weather's own clock, and how hard the planet spins against its sun (not at all if the sun stands still).

### The weather

There is one weather system. (The one before it, with its own model, cloud shapes and settings, is being taken out, part by part. The switch between the two, its model and its rows in the menu are gone; its drawing's code and the settings only that reads are still in some files, without rows, until they go too. The way back to the old one is the history on GitHub, from the tag `before-one-system`.)

The model (`AirModel.cs` and the other files of that name, `Globe.cs`, `Carry.cs`) works out the wind from pressure: belts round the planet that follow from how fast it spins and how large it is, the heat of the day, and lows that are born, travel, deepen and die. The wind carries warm and cold air and water. Where air runs together, meets a front or climbs a slope it makes a deep deck and steady rain, where the sun heats damp ground it makes heaps and showers, and over deserts next to nothing. The ground it knows is the one that `Survey.cs` reads, and the sun is the game's own. No storm of it stands higher than where the game's air ends.

`WeatherMap.New.cs` hosts it. A planet met for the first time gets a hundred quick steps on a few threads first, a second or two of work, and then the weather runs step by step on one thread. Once a step it fills every number of the weather's one map (`Conditions.cs`), and the older maps of the ground's height, lying snow and the views of "Show" as well, until each has a source of its own. If its steps stop on an error, the weather stands still as it was, is drawn as ever, the menu says so, and it is begun again after five seconds (and after thirty more, and then only by Retry or `/ws retry`). If the cloud's maps stop, the sky is drawn without cloud until they are tried again.

`WeatherMap.Pace.cs` keeps its time. Everything you see of the weather goes by one clock, the one that is shown, and that clock runs by the PC's own at just the time speed. The model does not drive it but keeps ahead of it: it takes its next step whenever the weather is known for less than twelve seconds to come (or, on a fast clock, for less than 0.6 seconds of yours). So the sky moves evenly from the first second after a load, a hot reload, a pause or a change of speed, and no heap of steps can pile up. On a clock too fast for the PC the shown clock goes as fast as the model can, and evenly. (The smaller the planet, the shorter the steps its weather may take: a 10 km planet tops out at a time speed of some 1,200.)

It is kept with the world, and comes back as it was last seen: the same lows in the same places, the same clouds, the same rain falling (see below). Which weather a planet has is begun from the planet's own number and a number that stands for the world, so every world has a weather of its own, also where two of them were made from one template. It comes through a hot reload to the last bit.

What it goes by was found on 22 December 2026: water that thins out with height and is given off by the ground, air on its way up a tower for some minutes, storms that cool and dry the air where they stand (`AirModel.StormsTook`, `WeatherMap.Storms.cs`), warm air that slides up over cold and so makes the wide cloud and long rain of the lows (`AirModel.Fronts.cs`), arms and broken tops (`AirModel.Arms.cs`). A state kept before that day has three fields fewer and its water in another measure; it is known by that and brought over as it is taken up (`AirModel.Goes`).

`AirModel.Wide.cs` holds the slow sums a second time, eight at once. They must give the same numbers as the plain ones; `tools\state-check.ps1 -New` says whether they do. So a rule changed in `AirModel.Step.cs` or `AirModel.Winds.cs` is to be changed there too.

Thirteen sliders at the top of the GLOBAL page, under the weather as it is now, are the owner's hand on it: how moist the air is, how hard it rains, how hard it blows, how much the sun heats, how much high cloud there is, how much dust flies and how fast the planet spins; how strongly the air rises, how readily it makes thunderstorms and how firm the lid over the heaps is; and how many lows there are, how wide and how strong. 1 is the planet's own weather. Three more (rain and snow, high cloud, dust storms) and the three of heaps and storms are so many times that; the others go by a curve from the least to the most that is still drawn well (`SettingCurve`). They are ordinary settings (`modelMoisture` and so on, `WeatherState.Model.cs`), not part of the weather that is kept with a world. The thread that steps the weather copies them into the model between two steps (`AirControls.cs`), and the weather goes over to them by itself: nothing begins afresh.

Over the sliders stands what the weather is doing now (`WeatherNow.cs`): the weather where you are, the number of lows with the nearest one's way and distance, the sun's day, how fast the weather's own time goes, and how long it takes at that until a control that was moved shows in full. (By itself the weather would take a long time to come round to some of them: nine tenths of what Moisture or Sun's heat does is there after 2.4 times as long as air takes to go one radius of the planet, on the stock planet four hours of the weather's time, `controls-check.ps1 -Soon`. So a few seconds after a control has been let go of, the weather is worked out again from a copy of its state from three such times back, with the controls as they stand, and what is shown glides over to it in two seconds: `WeatherMap.Turn.cs`, checked by the fourth part of `controls-check.ps1`. The same cells stay in the sky, each as far on in its life. Only where the clock runs so fast that the weather comes round by itself within some twenty seconds is this not done.)

The shape of the new cloud comes from the air that rises, and has no noise in it. Its edges are a thing of their own, put on afterwards, and `CLOUDS > Edges` takes every one of them away: what is left is the bare shape. With it on, every place of a cloud has one of five looks by what the weather is there: a grey sheet, a fair-weather heap, a tower, ice, or a cloud that is dying. Where one passes into another the two are mixed, so there is no line between them. `Colour each look` paints each in a colour of its own. Every look has four sliders, its strength, its size, its softness and one thing more, and each of them is so many times what is built in: 1 as designed, 0 none. What is built in stands in `CloudLooks.cs` (`Built`: two sizes of noise that push the surface in and out, how many metres it is from nothing to solid, how thick) and not in the settings file, so a change to it is seen by everybody. The noise pushes as far out as it pushes in, so edges neither add cloud nor take any away. With every strength at 0 the picture is the same to the pixel as with the edges switched off.

A storm's tower spreads out against the top of the weather into an anvil. The anvil goes by the greatest height its tower got to, not by the height of the moment: it stays when the tower has rained itself out and fallen together, the wind up there takes it away, it grows wider, thinner and ragged, and it is gone in the first half of the next cell's life in the same place (some half an hour on the stock planet). Nothing of it is kept or saved: the anvil the last cell left is worked out again from that cell's draw and the clock (`CellRule.Anvil.cs`).

### Kept with the world

The weather belongs to the world it is in. Whenever the game saves the world (by itself, by hand, on quitting, under another name) everything the weather has to keep goes into one file of the plugin's own in the world's folder, `WeatherSurfaces.bin`, and when the world is loaded it goes on from there, before its first step. So a world left without saving has the weather of its last save, one of the game's backups brings its own weather back, and a copy of a world has a copy of its weather. The same goes for what lies on the ground. `SETTINGS > Weather is kept with the world` turns it off; the line under it says when the file was last written and how large it is.

The file is put among the game's own files while the game is writing its save, and is swapped in, backed up and cleared away by the game with the rest. The plugin never touches the world's folder at any other time, and without the plugin the game clears the file away at its next save. In a world that somebody else saves (you joined a server or a friend) it is kept in `%AppData%\SpaceEngineers\WeatherSurfaces\worlds` instead. A file that is damaged or of another version is never used: it is put into `worlds\set aside`, the log says so, and the weather begins afresh.

The weather of each planet is kept under a name of its own (`air/...`). The planet you are at is kept and the last two you left. A world that is loaded goes on from just where it stood. Where the world went on without you (you were at another planet) its weather has gone on as well. A world saved with the weather system before this one has its old sections (`weather/...`); nothing reads them, the weather there begins afresh within seconds, and they are gone from the file at the next save. What lies on the ground is kept apart from them and stays.

Of the weather the file has the model's whole state from a few steps before the moment that is shown, and how each step since then was taken. When the world is loaded those few steps are taken again, on the weather's own thread: a quarter of a second of work on the stock planet, up to a second on one of 1,000 km. Then the shown clock, the numbers of the weather's map on either side of it, and so every cloud, are what they were, to the last bit. Nothing is rounded, which makes it 3.3 to 5.5 MB a planet. The copies are made by the weather's thread as it goes; a save only takes hold of one, so the game does not wait for it. The settings are yours and not the world's, so they are not in the file: a weather goes on under whatever they stand at. (If a finer reading of the ground was just being taken up at the save, or a setting moved that had not come to be seen everywhere yet (a second or two, as a rule), the sky is nearly the same and not to the last bit; saved in the two seconds in which the sky glides over to a moved setting, it is the one it was gliding to. A save while a new planet's weather is still being run in keeps what the world had of it before.)

`WorldStore.cs` is the one place for this. Its first lines say how a part of the plugin hands its state over, with an example; `WeatherMap.Keep.cs` and `WeatherMap.KeepNew.cs` are how a planet's weather does it (`WeatherMap.KeepHigh.cs`: how far the high sheet had come, which goes by what was shown before), and `GroundRecord.Keep.cs` how the ground does. `WorldFile.cs` is the file's form.

### Rain

Rain is the third material. Like every material it has two layers. The slow one is the surface getting wet: darker where the material soaks it up and shinier everywhere, built up and faded by the same per-object records as snow. The quick one is the rain arriving: drops, which follow how hard it is raining now (eased over a few seconds), not how wet the surface has become.

**Near the camera, drops are real objects.** For the grid the camera is in or right beside, the plugin keeps a few thousand drops, each with a place, a size and a speed, and moves them every frame (`DropSim.cs`):

- Size decides how a drop moves. Gravity's pull grows with a drop's volume and its grip with its width, so its speed down a wall goes with the square of its size (0.35 m/s for the largest at 1 g); the wind's push grows with its face and with the square of the air's speed. Below its grip speed a drop stays put. So in still air only the big ones run, a fair wind sets the middling ones going, and it takes a gale to shift the small ones.
- A sitting drop swells while it rains, until it is big enough to let go. A drop that lands on another joins it. A running drop takes up every drop it touches and grows, and loses a little water to its trail as it goes.
- A running drop has a path of its own: its heading drifts to one side and back, less the harder the wind pushes. Big ones move in fits and starts.

The drops are drawn each frame into three "water maps", one looking along each axis of the grid, each covering a square 2.7 m across around the camera at 1.6 mm a pixel. The maps are not wiped between frames, only faded. So the water a drop left behind is still there next frame: a trail is the path the drop really took. It bends where the wind turned, lasts a few seconds (less in a wind), thins as it dries and parts into beads. A map holds the drops, the trails, and where a drop has lately been (which is what clears the mist, the frost and the small drops from its path). A surface reads the map it faces most squarely: three texture reads, where the method before this did a few hundred calculations per pixel.

Drawing into the maps is done on a Direct3D context of the plugin's own, and the finished list of commands is played on the game's context with "restore state afterwards", so nothing the game has set up is disturbed.

**Everywhere else within 12 m** (further surfaces of that grid, other grids, the ground, characters) and for drops too fine for the maps, small drops and specks are worked out in the shader from position alone. They sit still until it blows hard, then stretch and slide; how far they have slid is added up by the plugin update by update, never worked out from the clock, so a change of wind or of a ship's speed cannot make them jump.

On metal and paint water is bumps that catch the light. On glass it has no colour of its own; what shows is the scene behind the pane. The game already gives the glass shader the finished picture of everything solid and its depth (it uses them for the safe-zone shield), in the newer of its two ways of drawing glass; for the older one, which draws the ship you are seated in among others, the plugin puts them in the same two slots itself. The water changes that picture in separate ways, each with its own setting:

- **Drops and trails** are small lenses: the scene taken from a little to one side, further the steeper the water's surface. Small drops are steeper, so a bright light behind the pane scatters into sparkles in the specks around it.
- **Mist:** the pane between drops is fogged. The view there is dimmed and blurred, and a drop, its trail and the path it has just swept are clear windows through it.
- **Frost:** fine, rough grain over the whole wet pane breaks the view up, like frosted glass. Also cleared by drops.
- **Warble** (off by default): slow, wide ripples of a film of water running over the pane.

One master setting, distortion, scales how far all of these bend the view; it does not change how much of each there is. A sample that would land on something in front of the pane is not used. On the side the water is on, the sky's reflection and the sun's glint are added.

### One drop system (branch `refactored-raindrops`)

The description above is of the two-part version: real drops in the water maps for the large ones, and separate small drops worked out in the shader. On this branch there is one system. Every drop near the camera is in the simulation, whatever its size, and there are no kinds of drop.

- A drop lands small, swells while it rains and joins any drop it lands on. Its size decides the rest: once gravity and wind beat its grip (the friction setting, and a grip of its own so drops of one size do not all go together) it lets go, runs, takes up what it touches and leaves a trail that is its real path.
- Sitting drops cost almost nothing. They are drawn into a fourth channel of the map and left; a fifteenth of them are looked at each frame to swell, dry, be redrawn, or let go. Only moving drops are stepped every frame. That allows up to 20,000 sitting and 2,500 moving drops per map.
- Every moving drop has a heading that drifts by its own amount and a speed with its own rhythm of hanging and surging. Two settings scale these for all drops: drop wander and speed variation.
- The maps cover 2 m across at 1.2 mm a pixel (it was 3.5 m at 2 mm), so small drops can be held.
- Beyond the maps, and for specks finer than a pixel, the shader draws a plain field of sitting drops from position alone. They do not move and have no settings of their own.
- Rain lands at a rate (the rain rate setting times the storm intensity: about 30 drops a square metre a second at 1 in the heaviest rain), and also falls straight onto the drops already there, which is how they swell. Nothing sets how many drops there are: that is the outcome of drops landing, joining, running off and drying. Intensity is the one thing that drives it.
- One set of controls: drop size, drop amount, drop friction, drop wander, speed variation, peak wind.

**Positions on a ship being flown.** An object's place and the camera's place must come from the same moment. The game draws a moving ship where it is at draw time, up to one update later than the plugin recorded it, by a different amount every frame. Pairing the recorded ship with the draw-time camera put everything on the ship in the wrong place by the ship's speed times that gap, which showed as every rain layer jumping about in flight. For an object the camera is riding on, the plugin now uses the camera position recorded together with the object.

### Rain and snow seen falling

The drops and flakes in the air round the camera are made by the graphics card as things (`RainDrops.cs`, `Shaders/RainDrops.hlsl`). They used to be searched for: every pixel of the screen went along its line of sight and looked in each square it crossed for a drop, some hundreds of tries whether or not there was one. That took 6 ms a frame for the number of drops that was usual then (2880 x 1620, an RTX 5080), and no setting changed it. It takes 0.1 ms now, and 0.7 to 0.8 ms for ten times as many.

- All drops are one field that stands still. They share one motion, their fall and the wind, so it is the camera that is taken through the field, the other way: `RainDrops.Move` adds that up from the camera's own steps. The field is cut into bricks, and where a drop is in its brick follows from the brick's number and its own. Nothing is remembered from one frame to the next, and the drops know nothing of the player.
- Each frame the card looks once at every brick: is it in sight, near enough, and does it rain there? Then it goes over the places of those that are left, throws out the drops that are hidden, sheltered or not there, lights the others and draws a thin strip for each. So the cost goes by the drops that are seen, and where no rain is near there is none.
- The sheets of rain under the clouds decide where drops are and how many: each drop asks a small map of that same rain at its own place. From outside they are seen falling inside the sheet and nowhere else.
- What keeps them off is asked for each drop: the blocks of the grids near by (`RainStops.cs`) and the ground over it (`RainTops.cs`).
- From 5 m out there are fewer the further off, each standing for more, and each has a distance of its own at which it is given up. So there is no edge where they stop and none come or go at once. Nearer than a pixel is wide no drop is drawn thinner, only fainter.
- A drop is seen drawn out along the way it goes past the camera in a thirtieth of a second. Standing still that is its fall. Flying, the rain comes at you as lines from ahead, held to some two metres, and there are fewer of them, so that each is still seen.
- A drop is a small lens: it shows what is behind it, turned over and pulled in from the sides, from a copy of the finished picture. It is lit once, where it is, by the sun with its shadows, the sky, the lamps near by and lightning. A flake is white and hides what is behind it.
- The room for drops is fixed (a million, and 130,000 near ones that are drawn last). With more than fits, the far ones are thinned out evenly. The picture is never drawn over more than 22 times on the mean, whatever the settings: past that there are fewer drops and each shows the more.

For pictures outside the game see the switches at the top of `RainDrops.Test.cs` (`Sky.TestRain` with `Sky.TestDropsTrue`, and `Sky.TestTime` for what it costs the card).

### Heavy rain baseline

`presets/heavy-rain.txt` holds the settings that were first judged to look right for heavy rain (2 December 2026): small drops at 0.68 size, large drops at 0.4, drop amount 3.07 set by hand, distortion 1.09, peak wind 100 m/s, friction 0.83, mist 0.67, frost 0.13, small drop trails on, warble off. It is the reference point for further tuning, and the likely top end of what AUTO should aim for in the heaviest rain.

### Air pressure

Weather needs air. Every effect is scaled by the air pressure at the camera, 0 in vacuum to 1 at a full atmosphere. It is the game's own air density there (`MyPlanet.GetAirDensity`, the value that drives atmospheric thrusters and parachutes), which is also what Realistic Sound Plus muffles sound by at its default settings, so the two mods agree on where the air ends.

- **A moon or planet without air has no weather.** Whether it has any is read from its definition and not from the pressure, for a moon can stand in the pressure of the planet beside it. On such a body there is no cloud, haze, rain, snow, dust, mist, lightning, wind or sound of weather, nothing builds up and nothing lies on the ground, whatever is set by hand. The heading of the menu then reads NO AIR HERE, SO NO WEATHER, and `/ws`, `/ws weather` and `/ws planet` say why. The clouds of a planet close by are still seen in its sky. Every part asks one answer, `Planets.AirHere`; `tools\planet-check.ps1` tries them all at some eighty places and reads the sources for any that does not ask.
- **How much air a planet has**, against the stock Earth-like planet, is one figure made from its definition (`PlanetFacts.AirAmount`: how dense the air is at the ground times how deep it is; 1 on the stock planet, 0 with no air, else 0.01 to 4). The weather goes by it: thin air holds less water, so there is less cloud and less rain. Dust flies more readily in it: less wind lifts it (`AirModel.Tell.cs`). `/ws planet` gives the figure.
- **Build-up** (snow, dust, wet surfaces): nothing new arrives in vacuum, and what is there goes up to five times sooner, by patches shrinking as always.
- **Drops:** the drop amount is multiplied by the pressure, so drops go one by one and shrink as they go. The real drops near the camera also boil off, in a couple of seconds in vacuum.

### The planet's own sky

The plugin's air takes its colour, its thickness, its depth and its brightness from the sky settings in the planet's own definition (`AtmosphereSettings`), so the alien planet is green, Mars tan, Europa and Titan nearly black, and a Workshop planet is whatever its author made it. All of it is a ratio to the stock Earth-like planet's settings: on that planet nothing is changed, to the pixel. `PlanetAir.cs` reads the settings and says what the game's sky makes of them; `docs-research/refactor/facts-planet-air.md` has where each number was found and why each is used as it is.

- Cloud stays white water or ice. It is lit by the planet's sky and by its sun through its air, and takes the colour of the haze in front of it.
- **Planet's own sky** (Atmosphere page, Colour of the air): how much of it is taken. 1 is all of it, 0 today's blue on every planet, over 1 makes more of it than its author did.
- The log says what was read when a planet is come upon (`sky red 1.00 green 0.50 ...`). A mod that changes a planet's sky while the game runs is followed within half a second.

### Fall speed

With `AUTO` on, the fall speed is the material's usual terminal speed on Earth (snow 1.5 m/s, dust 0.5, rain 7) times the square root of gravity over air density at the camera. Together with the wind direction and speed this gives the flow for a place without any hand-set numbers.

## Menu

Alt+W opens and closes the menu while you are in a world. It sits to the right with no background fade, so changes show in the world as you drag. Right-click a slider to restore its default. Values are remembered in `%AppData%\SpaceEngineers\WeatherSurfaces\settings.txt`.

- **Storm:** intensity, material, build time, fade time, and how fast rain washes snow and dust off.
- **Wind:** direction (0 to 360 degrees) and speed, each with an AUTO switch that locks the slider and takes the value from the game's weather; fall speed; FROM VIEW sets the direction from where you are looking.
- **Rain:** drop size, drop amount (0 to 4, with AUTO), distortion (master, 1 is normal), glass mist (0 to 1), glass frost (0 to 1), water warble (0 = off).
- **Surfaces:** scatter, sealed rooms on/off, terrain on/off, debug view.
- **Buttons:** Fill covers everything in the material in use at once, over whatever else lies there, and Clear takes everything off; Shaders rebuilds the overlay; Hot reload swaps in the newest DLL.

AUTO is a stand-in for now: direction is the way the game's current storm is travelling, and speed rises with its strength. Outside any weather the hand-set direction is kept with a light breeze.

`Debug view` paints the sealed-room test instead of the layer: red sealed, green open, blue outside any mapped grid.

When a setting goes, its name is put among the retired ones (`Settings.Retired`), so that an old file is read without a word and no later setting takes the name.

## Commands

| Command | Effect |
|---|---|
| `/ws 0.6` or `/ws intensity 0.6` | Storm intensity, 0 to 1 |
| `/ws off` | Stop the storm; what has built up fades |
| `/ws fill`, `/ws clear` | Cover everything in the material in use, or take everything off |
| `/ws snow`, `/ws dust`, `/ws rain` | Material |
| `/ws fall auto` | Fall speed from the material, gravity and air density |
| `/ws wind` | Wind blows the way you are looking |
| `/ws wind 90`, `/ws wind auto`, `/ws wind calm` | Heading in degrees, automatic, or zero speed |
| `/ws speed 8`, `/ws speed auto` | Wind speed in m/s, or automatic |
| `/ws fall 1.5`, `/ws build 30`, `/ws fade 120` | Fall speed, build time, fade time |
| `/ws scatter 0.3`, `/ws probe 0.6` | Speck amount; sealed-room probe distance in cells |
| `/ws drops size 1`, `/ws drops amount 1`, `/ws drops amount auto`, `/ws drops bend 1` | Rain drops: size (0.4 to 3), how many (0 to 2), how far the ones on glass bend the view (0 to 3) |
| `/ws drops push 1` | How hard moving air pushes drops (0 to 4). 1 is the realistic amount, 0 leaves gravity alone. Not in the menu |
| `/ws drops peak 50` | Air speed across a surface (m/s) at which rain on it reaches its peak movement, fully streaked. Also in the menu's Wind section |
| `/ws drops mist 0.3`, `/ws drops frost 0.3`, `/ws drops film 0` | Mist and frost on wet glass (0 to 1); the wide warble (0 to 2, 0 = off) |
| `/ws shelter on`, `/ws shelter off` | Sealed-room test, and its status |
| `/ws terrain on`, `/ws terrain off` | Terrain collects or not |
| `/ws debug` | Toggle the debug view |
| `/ws retry`, `/ws retry status` | Try again every part that has stopped on an error (the light volume, the air grid, the cloud drawing, cloud shadow in the game's sunlight, the weather model and its stepping, the survey of the ground, the record of what lies on it). A stopped part is tried again by itself after 5 seconds and once more after 30; its switch in the menu is never changed and reads ON: STOPPED meanwhile. With `status`, only says what is stopped and why |
| `/ws ground 1` to `5`, `/ws ground off`, `/ws ground` | Ground fault view: terrain in flat colours that say why lying snow is or is not drawn (1 ran, 2 which level of the ground record is read and its cells, 3 what is stored, 4 what removed it, 5 what is coming down on it now). Alone: how the record stands, in words. Not saved |
| `/ws test`, `/ws test stop` | The one test of the game's speed (PERFORMANCE.md): stand still for some two minutes, with 15 seconds of walking in it, and a report in plain words says how fast the game runs, what each part of ours costs and what makes long frames. The PERFORMANCE page has a button for it |
| `/ws farshadow volume on` or `off`, `/ws farshadow shift on` or `off`, `/ws farshadow off`, `/ws farshadow` | Two tests for far cloud shadows dropping below the ground on a very large planet: ground shadow worked out without the light volume, and the cloud base's far-ground shift left out. Alone: how they stand. Not saved |
| `/ws planet` | Which planet the plugin has itself on and what it read of it: radii, relief, where the air ends, gravity, the day, whether the sun moves, how hard the planet spins against it, and how the survey of its ground stands. Then what that planet makes of the settings, which are all set as for the game's 60 km planets: how many times as deep its weather is and its cloud as large, whether the game's figure for its air had to be held, and whether the weather had to be made shallower for the tallest storms to stay inside the game's air. |
| `/ws weather`, `/ws weather numbers` | What the weather is like where the camera is, in plain words: the sky, what falls, the wind, the cloud base, how warm it is, and what is near by and whether it is coming (storms, a front, rain, a dust storm, a low). `numbers` adds the figures it was told from. The first line under the weather model's rows on the WEATHER SYSTEMS page says the same. North is the upper end of the line the sun goes round, and the sun comes up in the east |
| `/ws menu` | Open or close the menu |
| `/ws reload` | Rebuild the shader override and reload the game's shaders |
| `/ws hotreload` | Swap in the newest built DLL without restarting |
| `/ws status` | Current values and whether each part is active |

## Hot reload

Same arrangement as Realistic Sound Plus. Pulsar loads `plugin.dll`, which holds only a small bootstrap (`HotReloadBootstrap.cs`). The bootstrap loads the real plugin from `%AppData%\SpaceEngineers\WeatherSurfaces\bin\WeatherSurfaces.Logic.dll`, read into memory so the file is never locked.

1. Build while the game is running. The build overwrites the logic copy; the game shows "new build ready".
2. Type `/ws hotreload`, or press `Hot reload` in the menu.

The menu's title line shows the build time and load number of the copy that is running. If the overlay shader changed, the new one is checked in the background and the game's shaders are reloaded when it passes; a chat line says when it is live. Build-up records are not kept across a hot reload. The planet's weather is: the weather model's whole state is handed to the new copy, which goes on from the same moment with no run-in (the log says `taken up where the copy of the plugin before left it`). Only a change to `HotReloadBootstrap.cs` needs a game restart.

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

```powershell
powershell -ExecutionPolicy Bypass -File "D:\Projects\Space Engineers Stuff\Plugins\Weather Surfaces\tools\overlay-check.ps1" -Out C:\Temp\overlay
```

All of them run without the game. `overlay-check.ps1` draws what the weather leaves on surfaces and glass over a made-up scene (`Shaders/OverlayStub.hlsl`: blocks, rooms with panes, a slanted pane, a tilted ship, a figure, ground and hills), with rain, snow and dust each on their own and together. It compares every number the overlay hands back to the game with an earlier version of the overlay, so a change meant to leave rain alone can be shown to leave it alone to the last bit. It also builds the game's own shaders with both versions in them and says how long each takes, how many instructions it has and how much stack the compiler needs. `-Out` keeps one sheet of pictures a scene. With `-Only drop-rows` it looks at all four rows about rain drops on glass: panes 1, 3, 6 and 12 m off and a long row of windows at every step, the rows moved while it rains, and with `-Hardware` what each step takes of the card (the environment variable `WS_DROP_ROWS` picks parts of it). With `-Only drop-sizes` it looks at the "Rain drop map size" row instead: the same drops at the same moment at every size, on a window and on the visor, as sheets of pictures (at 3840 x 2160 with `-Hardware`), and in numbers; it also changes the size while it rains and requires the map to be the same to the byte once it is back at full. `drop-size-fit.js` holds the sums behind the way drops are drawn into the smaller maps. `sim-check.ps1` runs the rain drop simulation, checks that it draws, and can write a water map to a picture. Every check that draws uses the graphics card by itself when it runs inside a turn on it (started through `card.ps1`) or with `-Hardware`; otherwise the processor stands in for the card, much slower, and one line says so and how to run it on the card (`tools\on-card.ps1`; `-Software` asks for the processor). `dome-compare.ps1` always stays in software: it holds two shader texts against each other to the bit. `check-all.ps1` (or `check.ps1 -WholeList`) runs the whole list, several at once: what draws nothing on the processor beside what draws on the card, each with its own output file and the same verdict as by itself. `check.ps1` compiles the override against the installed game's block, character and terrain shaders, reads the plugin's buffer layout back out of the compiled shader and compares it with what the plugin writes, applies every game patch, and tests the sealed-room flood, the position maths and the build-up rules. `hotreload-check.ps1` starts the bootstrap, reloads twice and checks the game patches always belong to the newest copy. It also checks that what one copy hands to the next arrives (the weather and what lies on the ground bit for bit). `state-check.ps1` runs the weather model, copies its whole state out to bytes and back, runs it on, and requires the result to be the same as a run never interrupted. `store-check.ps1` tests what is kept with a world, by running the game's own saving on made-up worlds in a scratch folder: states come back to the byte, damaged, cut short, newer and missing files, two worlds, two saves at once, backups, save as, someone else's world, a hot reload, and that nothing of the plugin's can make the game's save fail. The weather model has a part of its own in it (`-Only TheNewWeather` runs that alone, in half a minute): it is run, saved, lost and loaded again, and the clock, the map on either side of it and every cell round a place must be the same to the last bit, and the same again forty steps later as in a run never interrupted. Run all three after a game update.

`survey-list.ps1 -Check` tests what surfaces are taken for, the sun's path against the game's own sums, and the reading of the ground from start to finish on the stock planet's own maps, with a hot reload in the middle of it. Without `-Check` it lists every surface of every planet.

`conditions-check.ps1` tests the one map of the weather that everything else is to read (`Conditions.cs`): that it reads the same between its cells, over the poles and from one step of the weather to the next, on the processor and on the graphics card, and that its numbers belong together. It writes a picture of every field, of the model's weather or of one of fourteen made-up scenes (`-Scene 1` to `14`, or `all`).

Both that check and `state-check.ps1` (which shows that a planet's whole weather is in what is copied out of it, and goes on from there to the last bit) run the weather with more: `conditions-check.ps1 -Set "Sky.TestGround=<file>"` for a real planet's ground (`survey-list.ps1 -Save`), `Sky.TestDay` for another length of day (0: the sun stands still) and `Sky.TestAir` for thinner air; `state-check.ps1`, which also stops the weather on a made-up error while it runs and sees it begun again.

`pace-check.ps1` tests how the weather keeps time. It runs the real weather on a made-up clock, through a load, a hot reload, a beginning, pauses, a planet left and come back to, and every change of speed from 1 to 5,000, and writes out second by second how fast the shown clock went. `weather-list.ps1 -Ground <folder>` runs the weather on every planet that is installed, with the size, gravity, air and temperature its definition gives it and the ground that `survey-list.ps1 -Save <folder> -Stages` wrote down, and prints a table of how much of each kind of weather it has. With `-First` it tests the first seconds on a planet (`-Radius 10000,60000,250000,1000000` for any size), and with `-Coarse` that nothing jumps when the first, coarse reading of the ground is replaced by the full one.

`sun-check.ps1` tests the sun that the weather goes by at a fast clock (`WeatherMap.Beside`): that at time speed 1 and under it, where it is the world's own, everything is as it was to the last bit; that over 1 it goes round once in a day of the weather's own time; and that it goes back to the world's sun, without a jump in the weather, when the speed is 1 again, also through a save on the way. With `-Days 10` (and `-Held` for the way it was) it counts how much the maps of cloud and rain change from day to day.

`ground-check.ps1` tests the record of what lies on the ground (`GroundRecord.cs`): that snow, wet and dust build up and go as they should at one place; that weather set by hand wets the ground round the camera with the weather model off, and that there it lies and goes at every height alike, peaks and valleys, after the model has laid snow by height; that half a day of the model's weather leaves sensible things where they should lie, and the same when run twice; that the record comes back from its bytes; that the finer cells round the camera change nothing that lies on the ground by coming and going with it, and leave as much as the coarse ones would; and that the terrain's shader reads at every place what the plugin does, on planets from 10 to 1,000 km. It says how long a pass takes. With `-Out` it draws whole planets with the real overlay on their ground, the finer cells under a made-up snow shower, and the ground fault views.

`climate-check.ps1` counts what kinds of hours and days the weather gives. It runs the weather model (by its long steps; `-Model new-short` by its ordinary ones) by itself for `-Days` of the planet's days, with nothing drawn, looks at some 5,200 places spread over the planet, and says for each kind of climate how often it was clear, cloudy, foggy, wet, thundery, snowing or dusty there, how long such spells last, how often rain begins, how the wind, the cloud and the warmth are spread, and how many lows there are, how wide and how long they live. It sets the shares beside what is wanted of such a climate (`ClimateKinds.cs`), and writes a chart and a sheet of flat maps. The planet can be the made-up one, one that is all desert or all ice, or a real one whose ground was written down with `survey-list.ps1 -Save`, at any size, under any day or a sun that stands still, and with any air. `-Against` tells what has moved since an earlier count, and `-Words` only tries the words that `/ws weather` speaks in. What counts as what is in one table (`KindLimit` in `WeatherKinds.cs`).

```powershell
powershell -ExecutionPolicy Bypass -File "D:\Projects\Space Engineers Stuff\Plugins\Weather Surfaces\tools\climate-check.ps1" -Ground C:\Temp\EarthLike.ground -Days 100 -Out C:\Temp\climate
```

`controls-check.ps1 -Ground <EarthLike.ground>` sets each of the weather's controls to 0, to a half and to 2, runs the planet for ten hours of its time each way, and holds what comes of it against what the menu's help promises of that control. So after the weather's own numbers have been tuned it says which help text has to be put right; the promises stand in numbers at the head of the script. Then it moves each one for a while and puts it back, and looks whether the weather has forgotten it ten crossings later (a crossing is the time the wind takes to go a planet's radius: 100 minutes of the weather's time on the stock planet), or, where the ground is still wet from a great heat, fifteen; and it runs the weather with all of them at 0, at 3 and at random, to see that nothing breaks. It takes a quarter of an hour and more; `-Part`, `-Only` and `-Values` ask for less, and `-From <its output>` judges an earlier run again without running anything.

`one-test-check.ps1` runs `/ws test` (PERFORMANCE.md) from its first second to its report, on a made-up clock with made-up frames whose answer is known; ends it in the middle in every way there is and looks that everything is back on; and counts that its clean parts ask no card timer, write no row and make no memory. `-Show <file>` keeps the report of the made-up test, to be read.

`perf-page-check.ps1` looks at the PERFORMANCE page's own rows (PerfPage.cs): what each reads at each step, the slider over them all with the owner's own steps coming back, and what `/ws test` measures of them. It needs Node.js.

`wet-check.ps1` looks at what working out wetness and rain shelter less often does (no longer a row, it saves too little) and at the PERFORMANCE page's "Grids with own light": each step's picture against full quality, standing still and on the move, and with `-Time -Hardware` what each saves.

`menu-check.ps1` lays out every page of the menu with the plugin's own code and the game's own controls and letters, and says what lies over something else, runs out of the page or has been left standing as a heading over nothing. With `-RefDll <an earlier build>` it also compares the pages with that build's (with its switch on, if it had one), control by control: only rows whose names are retired may be gone. `-Picture <folder>` draws the weather page and the cloud page. Nothing of the game is started.

`air-check.ps1` draws the sky of every planet with air, the game's own and every installed Workshop planet's, beside what the game's own sky shader would make of the same view (`AirStock.cs` is that shader worked out line for line). It first checks the figures and says `AIR CHECK PASSED`: the stock planet's exactly 1, every planet's exactly the stock one's with none of its own sky asked for, and 20,000 made-up skies of wild numbers all fit to draw with. `-Planets "Mars,Alien@"` (`@`: the game's own and no other of that name), `-Views day,low,dusk,orbit`, `-Size -1` for each planet's own size, `-Views ""` for the figures alone.

## Open issues

### Graphics device lost, 2 December 2026, 20:25 (not diagnosed)

The game stopped with "Graphics device driver has crashed" after about three hours of play and eleven hot reloads in the session, on an RTX 5080. What the logs show (`SpaceEngineers_20261202_172755339.log` and the matching `VRageRender-DirectX11` log):

- 20:25:11 the game's main menu screen closed; about four seconds later the render thread stopped answering, and the game thread waited on it for 14 seconds.
- 20:25:29 every Direct3D call on every render thread failed at once with `DXGI_ERROR_DEVICE_REMOVED`. The rain drop simulation's call was one of them (`DropSim.Step`, at the point where its commands are played on the game's context) and it switched itself off, as designed.
- The driver's own crash report (Aftermath) returned nothing, and the reason code for the removal was not logged.
- The game's last memory report, 15 seconds before, listed 11.7 GB of textures.

What is not known: whether the plugin caused it. The simulation is the only new work on the graphics card and its call is in the failure list, but so is every other call, so that alone shows nothing. Two things to rule out next time: graphics memory growing across hot reloads (each reload makes new water maps; the old ones should be released), and the simulation's drawing when the frame rate drops very low.

If it happens again: note whether a hot reload or the Shaders button was used shortly before, and whether the game's menu was open.

## Known limits of this build

- Build-up on grids and people is not saved: it is lost on a hot reload, a world reload or a restart. (What lies on the ground is kept through all three.)
- The fine cells of the ground are kept round you only. Where you have been and left, a shower's track is still there, but with soft edges (740 m to a cell on a 60 km planet), also when you come back. On a planet of 1,000 km the finest cells are 770 m wide: two finer levels are made, and it would take four (`GroundRecord.NearMost`).
- Showers leave nothing on the ground yet. Steady rain, steady snow and drizzle do. (The showers' cells are known only near the camera so far, and what lies on the ground must not depend on where you are. `GroundRecord.Asks` and `GroundRecord.Comes` are the one place that says how hard it comes down.)
- Terrain shows what lies on it only on the planet whose weather is being kept, the one you are near or were last near. Other planets, moons and asteroids are left alone.
- Only the planet whose weather is being kept has our cloud and air, and only out to five of its radii. From five to six they give way to the game's own air and cloud of that planet, by one share, and from six on it is the game's alone; every other planet in the sky always has the game's own. (Ours carried on further would cost some 2 ms a frame on the graphics card however small the planet looked.)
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
- For the same reason, two things inside a window block's own cell are not told apart. A window with an inner and an outer pane shows drops (or the back of the snow) on both when seen from indoors, and the frame faces on the room side of a slanted window collect as if they were outside. The fix is to read where the glass sits in each window model and pass that to the shader; not done yet.
- Wet glass shows only solid things behind the pane, bent or blurred. Where mist or the film covers a pane, the pane is drawn solid, so other see-through things behind it (another pane, smoke, thruster flames) are mixed in by the game's blending without being bent or blurred, and show fainter than through dry glass.
- Real drops, trails and merging exist only within about 1.3 m of the camera, on the one grid the camera is in or beside. Beyond that, and on other grids, the ground and characters, there are only the small drops.
- A surface reads the water map it faces most squarely, so two surfaces directly behind one another along a grid axis show the same drops, and on a steeply slanted pane drops are stretched a little.
- The water maps do not know which surfaces are indoors. Drops are simply not shown where a surface is sheltered, so a drop can appear to run out from under a sheltered edge.
- After roughly half an hour of small drops sliding on an object, they rearrange once (the added-up distance wraps to keep the numbers exact).
- Reflections do not show the layer.
