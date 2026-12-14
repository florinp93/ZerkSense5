using ZerkSense5.Pricing;

namespace ZerkSense5.UI.Hub;

static class HubMock
{
    static DateTime Ago(double days) => DateTime.Now.AddDays(-days);

    public static List<HubGame> Many(IReadOnlyList<HubGame> source, int count) =>
        Enumerable.Range(0, count).Select(i =>
        {
            var g = source[i % source.Count];
            int copy = i / source.Count;
            return new HubGame
            {
                Key = copy == 0 ? g.Key : $"{g.Key}#{copy}",
                Title = copy == 0 ? g.Title : $"{g.Title} {copy + 1}",
                SteamAppId = g.SteamAppId,
                Platform = g.Platform,
                Store = g.Store,
                Emulator = g.Emulator,
                Year = g.Year,
                Genre = g.Genre,
                Developer = g.Developer,
                Pad = g.Pad,
                Engine = g.Engine,
                Installed = g.Installed,
                Owned = g.Owned,
                LastPlayed = g.LastPlayed == default ? default : g.LastPlayed.AddDays(-copy),
                Hours = g.Hours,
            };
        }).ToList();

    public static List<HubGame> Library()
    {
        var games = new List<HubGame>
        {
            new() { Key = "steam:1091500", Title = "Cyberpunk 2077", SteamAppId = 1091500, Year = 2020, Genre = "Action RPG", Developer = "CD PROJEKT RED", Publisher = "CD PROJEKT RED",
                Description = "An open-world action RPG set in Night City, a megalopolis run by corporations, where you play a mercenary chasing a one-of-a-kind implant.",
                LastPlayed = Ago(0.1), Hours = 143, Pad = PadSupport.DualSenseFull, Engine = "REDengine 4", Tech = ["DLSS 3.5", "FSR 3", "XeSS", "Path tracing", "HDR"],
                LastFps = 86, LastLow = 64, Expected = (78, 92, 86), Contributors = 214, Confidence = "High", TargetFps = 60 },
            new() { Key = "steam:1245620", Title = "ELDEN RING", SteamAppId = 1245620, Year = 2022, Genre = "Action RPG", Developer = "FromSoftware", Publisher = "Bandai Namco",
                Description = "A vast fantasy world to cross on foot and horseback, with open fields, sprawling dungeons and bosses that reward patience.",
                LastPlayed = Ago(1), Hours = 212, Pad = PadSupport.PlayStation, Engine = "FromSoftware engine", Api = "DirectX 12", Tech = ["Ray tracing", "60 fps cap"],
                LastFps = 60, LastLow = 52, Expected = (58, 60, 60), Contributors = 388, Confidence = "High" },
            new() { Key = "steam:2215430", Title = "Ghost of Tsushima DIRECTOR'S CUT", SteamAppId = 2215430, Year = 2024, Genre = "Action adventure", Developer = "Sucker Punch, Nixxes", Publisher = "PlayStation Publishing",
                Description = "A samurai on Tsushima island in 1274 fights the Mongol invasion, trading the code of honour for the ways of the ghost.",
                LastPlayed = Ago(2), Hours = 61, Pad = PadSupport.DualSenseFull, Engine = "Sucker Punch engine", Tech = ["DLSS 3", "FSR 3", "XeSS", "HDR"],
                LastFps = 104, LastLow = 81, Expected = (96, 112, 104), Contributors = 97, Confidence = "High" },
            new() { Key = "steam:1817070", Title = "Marvel's Spider-Man Remastered", SteamAppId = 1817070, Year = 2022, Genre = "Action", Developer = "Insomniac Games, Nixxes", Publisher = "PlayStation Publishing",
                Description = "Swing across Manhattan as a more experienced Peter Parker, juggling crime, science and a city that needs him.",
                LastPlayed = Ago(3), Hours = 38, Pad = PadSupport.DualSenseFull, Engine = "Insomniac engine", Tech = ["DLSS 3", "FSR 2", "Ray-traced reflections", "HDR"],
                LastFps = 118, LastLow = 79, Expected = (101, 124, 115), Contributors = 151, Confidence = "High" },
            new() { Key = "steam:1649240", Title = "Returnal", SteamAppId = 1649240, Year = 2023, Genre = "Roguelike shooter", Developer = "Housemarque, Climax", Publisher = "PlayStation Publishing",
                Description = "A pilot crashes on a shifting alien planet and relives each death, pushing deeper through a loop that never plays out the same way twice.",
                LastPlayed = Ago(6), Hours = 27, Pad = PadSupport.DualSenseFull, Engine = "Unreal Engine 4", Tech = ["DLSS 2", "FSR 1", "Ray tracing"], Expected = (88, 104, 96), Contributors = 41, Confidence = "Medium" },
            new() { Key = "steam:1850570", Title = "DEATH STRANDING DIRECTOR'S CUT", SteamAppId = 1850570, Year = 2022, Genre = "Action adventure", Developer = "Kojima Productions", Publisher = "505 Games",
                Description = "A courier reconnects a broken America one delivery at a time, across a landscape haunted by things from the other side.",
                LastPlayed = Ago(12), Hours = 54, Pad = PadSupport.DualSenseFull, Engine = "Decima", Tech = ["DLSS 2", "FSR 2", "XeSS"], LastFps = 132, LastLow = 98, Expected = (118, 140, 130), Contributors = 66, Confidence = "High" },
            new() { Key = "steam:814380", Title = "Sekiro: Shadows Die Twice", SteamAppId = 814380, Year = 2019, Genre = "Action", Developer = "FromSoftware", Publisher = "Activision",
                Description = "A shinobi with a prosthetic arm sets out to rescue his young lord in a brutal, precise sword-fighting game.",
                LastPlayed = Ago(30), Hours = 49, Pad = PadSupport.Xbox, Engine = "FromSoftware engine", Api = "DirectX 11", Tech = ["60 fps cap"], LastFps = 60, LastLow = 57, Expected = (60, 60, 60), Contributors = 120, Confidence = "High" },
            new() { Key = "steam:1593500", Title = "God of War", SteamAppId = 1593500, Year = 2022, Genre = "Action adventure", Developer = "Santa Monica Studio, Jetpack", Publisher = "PlayStation Publishing",
                Description = "Kratos and his son Atreus journey through the Norse wilds to scatter a wife and mother's ashes from the highest peak.",
                LastPlayed = Ago(45), Hours = 33, Pad = PadSupport.DualSense, Engine = "Santa Monica engine", Api = "DirectX 11", Tech = ["DLSS 2", "FSR 2"], LastFps = 112, LastLow = 84, Expected = (104, 120, 112), Contributors = 132, Confidence = "High" },
            new() { Key = "steam:1174180", Title = "Red Dead Redemption 2", SteamAppId = 1174180, Year = 2019, Genre = "Open world", Developer = "Rockstar Games", Publisher = "Rockstar Games",
                Description = "Outlaw Arthur Morgan rides with the Van der Linde gang as the frontier closes in at the end of the Wild West.",
                LastPlayed = Ago(80), Hours = 96, Pad = PadSupport.PlayStation, Engine = "RAGE", Api = "Vulkan", Tech = ["DLSS 2", "FSR 2"], LastFps = 74, LastLow = 55, Expected = (68, 80, 74), Contributors = 290, Confidence = "High" },
            new() { Key = "steam:292030", Title = "The Witcher 3: Wild Hunt", SteamAppId = 292030, Year = 2015, Genre = "Action RPG", Developer = "CD PROJEKT RED", Publisher = "CD PROJEKT RED",
                Description = "Geralt of Rivia searches a war-torn continent for the child of prophecy while the Wild Hunt closes in.",
                LastPlayed = Ago(140), Hours = 180, Pad = PadSupport.DualSenseFull, Engine = "REDengine 3", Tech = ["DLSS 3", "FSR 2", "Ray tracing"], LastFps = 92, LastLow = 66, Expected = (85, 99, 92), Contributors = 175, Confidence = "High" },
            new() { Key = "steam:1086940", Title = "Baldur's Gate 3", SteamAppId = 1086940, Year = 2023, Genre = "RPG", Developer = "Larian Studios", Publisher = "Larian Studios",
                Description = "A party of unlikely companions with a parasite in their heads searches for a cure in a deep, reactive role-playing game.",
                LastPlayed = Ago(20), Hours = 120, Pad = PadSupport.PlayStation, Engine = "Divinity 4.0", Api = "Vulkan", Tech = ["DLSS 2", "FSR 2"], LastFps = 98, LastLow = 61, Expected = (88, 104, 96), Contributors = 240, Confidence = "High", RecentlyAdded = true },
            new() { Key = "steam:2050650", Title = "Resident Evil 4", SteamAppId = 2050650, Year = 2023, Genre = "Survival horror", Developer = "Capcom", Publisher = "Capcom",
                Description = "Leon S. Kennedy travels to rural Spain to rescue the president's daughter from a cult with a terrible secret.",
                Hours = 0, Pad = PadSupport.DualSenseFull, Engine = "RE Engine", Tech = ["FSR 2", "Ray tracing", "HDR"], Expected = (110, 130, 120), Contributors = 88, Confidence = "High", RecentlyAdded = true },
            new() { Key = "steam:553850", Title = "HELLDIVERS 2", SteamAppId = 553850, Year = 2024, Genre = "Co-op shooter", Developer = "Arrowhead", Publisher = "PlayStation Publishing",
                Description = "Elite soldiers drop onto hostile planets to spread managed democracy, one friendly-fire incident at a time.",
                LastPlayed = Ago(4), Hours = 77, Pad = PadSupport.DualSenseFull, Engine = "Autodesk Stingray", Api = "DirectX 12", Tech = ["FSR 1"], LastFps = 71, LastLow = 48, Expected = (64, 78, 71), Contributors = 310, Confidence = "High" },
            new() { Key = "steam:2358720", Title = "Black Myth: Wukong", SteamAppId = 2358720, Year = 2024, Genre = "Action RPG", Developer = "Game Science", Publisher = "Game Science",
                Description = "The Destined One retraces the steps of the Monkey King through landscapes drawn from Journey to the West.",
                LastPlayed = Ago(60), Hours = 41, Pad = PadSupport.DualSenseFull, Engine = "Unreal Engine 5", Tech = ["DLSS 3.5", "FSR 3", "XeSS", "Path tracing"], LastFps = 66, LastLow = 49, Expected = (58, 72, 66), Contributors = 182, Confidence = "High" },
            new() { Key = "steam:1145360", Title = "Hades", SteamAppId = 1145360, Year = 2020, Genre = "Roguelike", Developer = "Supergiant Games", Publisher = "Supergiant Games",
                Description = "The son of Hades fights his way out of the underworld, again and again, with help from the gods of Olympus.",
                LastPlayed = Ago(9), Hours = 64, Pad = PadSupport.PlayStation, Engine = "Supergiant engine", Api = "DirectX 11", LastFps = 240, LastLow = 180, Expected = (230, 300, 260), Contributors = 140, Confidence = "High" },
            new() { Key = "steam:367520", Title = "Hollow Knight", SteamAppId = 367520, Year = 2017, Genre = "Metroidvania", Developer = "Team Cherry", Publisher = "Team Cherry",
                Description = "A small knight descends into a ruined insect kingdom full of secrets, tough fights and hand-drawn caverns.",
                LastPlayed = Ago(90), Hours = 52, Pad = PadSupport.PlayStation, Engine = "Unity", Api = "DirectX 11", LastFps = 144, LastLow = 140, Expected = (144, 144, 144), Contributors = 75, Confidence = "High" },
            new() { Key = "steam:105600", Title = "Terraria", SteamAppId = 105600, Year = 2011, Genre = "Sandbox", Developer = "Re-Logic", Publisher = "Re-Logic",
                Description = "Dig, build, fight and explore a 2D world that keeps opening up into new biomes and bosses.",
                LastPlayed = Ago(200), Hours = 310, Pad = PadSupport.Xbox, Engine = "XNA / FNA", Api = "DirectX 9", LastFps = 60, LastLow = 59 },
            new() { Key = "steam:413150", Title = "Stardew Valley", SteamAppId = 413150, Year = 2016, Genre = "Farming sim", Developer = "ConcernedApe", Publisher = "ConcernedApe",
                Description = "Inherit your grandfather's farm, grow crops, raise animals and become part of a small valley town.",
                LastPlayed = Ago(15), Hours = 88, Pad = PadSupport.Xbox, Engine = "MonoGame", Api = "OpenGL", LastFps = 60, LastLow = 60 },
            new() { Key = "steam:1551360", Title = "Forza Horizon 5", SteamAppId = 1551360, Year = 2021, Genre = "Racing", Developer = "Playground Games", Publisher = "Xbox Game Studios",
                Description = "An open-world racing festival across Mexico, from volcano roads to jungle tracks and city streets.",
                LastPlayed = Ago(25), Hours = 70, Pad = PadSupport.Xbox, Engine = "ForzaTech", Tech = ["DLSS 3", "FSR 2", "Ray tracing"], LastFps = 121, LastLow = 96, Expected = (112, 128, 120), Contributors = 260, Confidence = "High", Store = "Xbox" },
            new() { Key = "epic:hogwarts", Title = "Hogwarts Legacy", SteamAppId = 990080, Year = 2023, Genre = "Action RPG", Developer = "Avalanche Software", Publisher = "Warner Bros. Games",
                Description = "A fifth-year student arrives at Hogwarts in the 1800s with a rare ability and an ancient secret.",
                Hours = 22, LastPlayed = Ago(70), Pad = PadSupport.DualSenseFull, Engine = "Unreal Engine 4", Tech = ["DLSS 3", "FSR 2", "XeSS", "Ray tracing"], LastFps = 79, LastLow = 44, Expected = (70, 88, 79), Contributors = 205, Confidence = "High", Store = "Epic Games" },
            new() { Key = "gog:witcher", Title = "Cyberpunk 2077: Phantom Liberty", SteamAppId = 2138330, Year = 2023, Genre = "Expansion", Developer = "CD PROJEKT RED", Publisher = "CD PROJEKT RED",
                Description = "A spy-thriller expansion set in Dogtown, a walled district at the edge of Night City.",
                Hours = 19, LastPlayed = Ago(8), Pad = PadSupport.DualSenseFull, Engine = "REDengine 4", Tech = ["DLSS 3.5", "Path tracing"], LastFps = 81, LastLow = 60, Expected = (74, 88, 81), Contributors = 120, Confidence = "High", Store = "GOG" },
            new() { Key = "steam:1888930", Title = "The Last of Us Part I", SteamAppId = 1888930, Year = 2023, Genre = "Action adventure", Developer = "Naughty Dog, Iron Galaxy", Publisher = "PlayStation Publishing",
                Description = "Joel escorts Ellie across a collapsed America in a remake of a story about survival and what people owe each other.",
                Hours = 0, Pad = PadSupport.DualSenseFull, Engine = "Naughty Dog engine", Tech = ["DLSS 2", "FSR 2"], Expected = (72, 90, 82), Contributors = 160, Confidence = "High", RecentlyAdded = true },
            new() { Key = "port:dantes", Title = "Dante's Inferno", Year = 2010, Genre = "Action", Developer = "Visceral Games", Publisher = "Electronic Arts", Platform = "PC", Store = "Native port",
                Description = "A recompiled native PC port of the Xbox 360 game, with its own Vulkan renderer. Dante descends the nine circles to win back Beatrice.",
                LastPlayed = Ago(0.5), Hours = 14, Pad = PadSupport.Xbox, Engine = "Xbox 360 recompilation", Api = "Vulkan", Port = "Recompiled Xbox 360 release", LastFps = 60, LastLow = 58, TargetFps = 30 },
            new() { Key = "rom:ps2-sotc", Title = "Shadow of the Colossus", Year = 2005, Genre = "Adventure", Developer = "Team Ico", Publisher = "Sony", Platform = "PS2", Store = "ROM", Emulator = "PCSX2",
                Description = "A lone wanderer hunts sixteen giants across a forbidden land to bring a girl back to life.",
                LastPlayed = Ago(18), Hours = 9, Pad = PadSupport.PlayStation, Engine = "Team Ico engine", Api = "Vulkan (emulated)", LastFps = 30, LastLow = 29, TargetFps = 30 },
            new() { Key = "rom:ps2-gt4", Title = "Gran Turismo 4", Year = 2004, Genre = "Racing", Developer = "Polyphony Digital", Publisher = "Sony", Platform = "PS2", Store = "ROM", Emulator = "PCSX2",
                Description = "More than 700 cars and 50 tracks in the PlayStation 2's definitive driving simulator.",
                LastPlayed = Ago(40), Hours = 31, Pad = PadSupport.PlayStation, Api = "Vulkan (emulated)", LastFps = 60, LastLow = 59, TargetFps = 60 },
            new() { Key = "rom:ps3-ds", Title = "Demon's Souls", Year = 2009, Genre = "Action RPG", Developer = "FromSoftware", Publisher = "Sony", Platform = "PS3", Store = "ROM", Emulator = "RPCS3",
                Description = "The kingdom of Boletaria is swallowed by a colourless fog, and only the dead can push back into it.",
                LastPlayed = Ago(33), Hours = 22, Pad = PadSupport.PlayStation, Api = "Vulkan (emulated)", LastFps = 30, LastLow = 27, TargetFps = 30 },
            new() { Key = "rom:x360-halo3", Title = "Halo 3", Year = 2007, Genre = "Shooter", Developer = "Bungie", Publisher = "Microsoft", Platform = "Xbox 360", Store = "ROM", Emulator = "Xenia",
                Description = "Master Chief returns to Earth to finish the fight against the Covenant.",
                LastPlayed = Ago(100), Hours = 6, Pad = PadSupport.Xbox, Api = "Direct3D 12 (emulated)", LastFps = 29, LastLow = 21, TargetFps = 30 },
            new() { Key = "rom:wii-galaxy", Title = "Super Mario Galaxy", Year = 2007, Genre = "Platformer", Developer = "Nintendo EAD Tokyo", Publisher = "Nintendo", Platform = "Wii", Store = "ROM", Emulator = "Dolphin",
                Description = "Planet-hopping platforming across tiny worlds with their own gravity.",
                LastPlayed = Ago(55), Hours = 12, Pad = PadSupport.Xbox, Api = "Vulkan (emulated)", LastFps = 60, LastLow = 60, TargetFps = 60 },
        };
        games[0].Favorite = games[1].Favorite = games[2].Favorite = games[22].Favorite = games[14].Favorite = true;
        games.AddRange(Owned());
        return games;
    }

    public static List<HubGame> Owned() =>
    [
        new() { Key = "steam:1938090", Title = "Call of Duty", SteamAppId = 1938090, Year = 2023, Genre = "Shooter", Developer = "Infinity Ward", Publisher = "Activision",
            Description = "Campaign, multiplayer and co-op modes in one launcher.", Installed = false, Owned = true, Pad = PadSupport.Xbox,
            Download = new ZerkSense5.Games.StoreDownload("steam:1938090", 1938090, "Call of Duty", ZerkSense5.Games.DownloadStage.Downloading, 41_200_000_000, 96_400_000_000, 58_300_000) },
        new() { Key = "steam:1203220", Title = "NARAKA: BLADEPOINT", SteamAppId = 1203220, Year = 2021, Genre = "Battle royale", Developer = "24 Entertainment", Publisher = "NetEase Games",
            Description = "Martial-arts battle royale with grappling hooks and melee combat.", Installed = false, Owned = true, Pad = PadSupport.Xbox, Hours = 6 },
        new() { Key = "steam:620", Title = "Portal 2", SteamAppId = 620, Year = 2011, Genre = "Puzzle", Developer = "Valve", Publisher = "Valve",
            Description = "Think with portals through Aperture Science, alone or with a friend.", Installed = false, Owned = true, Pad = PadSupport.Xbox, Hours = 14 },
    ];

    static PriceQuote Sample(int steamAppId, string slug, decimal retail, decimal keyshops, decimal lowRetail, decimal lowKeyshops) =>
        new(steamAppId, "", $"https://gg.deals/game/{slug}/", retail, keyshops, lowRetail, lowKeyshops, "EUR", DateTimeOffset.UtcNow.AddMinutes(-20));

    public static (List<HubGame> Games, List<HubGame> Featured, List<HubRail> Rails) DiscoverPage()
    {
        var games = Discover();
        HubGame G(int id) => games.First(g => g.SteamAppId == id);
        var featured = new[] { 1903340, 2322010, 2124490, 2379780, 2420110 }.Select(G).ToList();
        var rails = new List<HubRail>
        {
            new("Recommended for you", new[] { 1817190, 2183900, 2909400, 1774580, 2246340 }.Select(G).ToList(), note: "From the games you play most"),
            new("Because you played ELDEN RING", new[] { 1774580, 2246340, 2909400, 2420110 }.Select(G).ToList()),
            new("Top rated Action RPG", new[] { 2909400, 1903340, 2420110, 2246340 }.Select(G).ToList(), note: "A tag you play a lot"),
            new("Top sellers", new[] { 2246340, 2183900, 1971870, 1364780, 2379780, 2322010 }.Select(G).ToList(), note: "On Steam this week"),
        };
        return (games, featured, rails);
    }

    public static List<HubGame> Discover() =>
    [
        new() { Key = "steam:2322010", Tags = "Action · Adventure · Story Rich", Reviews = "Overwhelmingly Positive", ReviewPercent = 95, Reason = "Because you played God of War", Title = "God of War Ragnarök", SteamAppId = 2322010, Year = 2024, Genre = "Action adventure", Developer = "Santa Monica Studio, Jetpack", Publisher = "PlayStation Publishing",
            Description = "Kratos and Atreus face the end of the Nine Realms as Fimbulwinter takes hold.", Installed = false, Pad = PadSupport.DualSenseFull,
            Engine = "Santa Monica engine", Tech = ["DLSS 3", "FSR 3", "XeSS", "HDR"], Expected = (92, 110, 101), Contributors = 118, Confidence = "High", Price = Sample(2322010, "god-of-war-ragnarok", 34.16m, 27.17m, 32.55m, 27.17m) },
        new() { Key = "steam:2420110", Tags = "Open World · Action RPG · Post-apocalyptic", Reviews = "Very Positive", ReviewPercent = 89, Reason = "Because you played Ghost of Tsushima", Title = "Horizon Forbidden West", SteamAppId = 2420110, Year = 2024, Genre = "Action RPG", Developer = "Guerrilla, Nixxes", Publisher = "PlayStation Publishing",
            Description = "Aloy heads west into a land of machines and storms to find the source of a spreading blight.", Installed = false, Pad = PadSupport.DualSenseFull,
            Engine = "Decima", Tech = ["DLSS 3", "FSR 3", "XeSS", "HDR"], Expected = (84, 102, 93), Contributors = 141, Confidence = "High", Price = Sample(2420110, "horizon-forbidden-west-complete-edition", 25.50m, 20.49m, 24.46m, 19.79m) },
        new() { Key = "steam:2246340", Tags = "Action · Hunting · Co-op", Reviews = "Mixed", ReviewPercent = 68, Reason = "Because you played ELDEN RING", Title = "Monster Hunter Wilds", SteamAppId = 2246340, Year = 2025, Genre = "Action RPG", Developer = "Capcom", Publisher = "Capcom",
            Description = "Hunters track living ecosystems across the Forbidden Lands, where weather changes the hunt.", Installed = false, Pad = PadSupport.PlayStation,
            Engine = "RE Engine", Tech = ["DLSS 3", "FSR 3", "Ray tracing"], Expected = (52, 68, 61), Contributors = 260, Confidence = "Medium", Price = Sample(2246340, "monster-hunter-wilds", 23.59m, 19.18m, 16.79m, 11.80m) },
        new() { Key = "steam:1903340", Tags = "RPG · Turn-Based Combat · Story Rich", Reviews = "Overwhelmingly Positive", ReviewPercent = 96, Reason = "Because you played Baldur's Gate 3", Title = "Clair Obscur: Expedition 33", SteamAppId = 1903340, Year = 2025, Genre = "RPG", Developer = "Sandfall Interactive", Publisher = "Kepler Interactive",
            Description = "Each year the Paintress erases everyone of a certain age; Expedition 33 sets out to stop her.", Installed = false, Pad = PadSupport.PlayStation,
            Engine = "Unreal Engine 5", Tech = ["DLSS 3", "FSR 3", "XeSS"], Expected = (70, 86, 78), Contributors = 77, Confidence = "Medium", Price = Sample(1903340, "clair-obscur-expedition-33", 32.05m, 19.78m, 21.57m, 17.58m) },
        new() { Key = "steam:2124490", Tags = "Psychological Horror · Survival Horror · Remake", Reviews = "Very Positive", ReviewPercent = 90, Reason = "Because you played Resident Evil 4", Title = "SILENT HILL 2", SteamAppId = 2124490, Year = 2024, Genre = "Survival horror", Developer = "Bloober Team", Publisher = "Konami",
            Description = "James Sunderland comes to Silent Hill after a letter from his wife, who died three years ago.", Installed = false, Pad = PadSupport.DualSenseFull,
            Engine = "Unreal Engine 5", Tech = ["DLSS 3", "FSR 3", "Ray tracing"], Expected = (55, 70, 62), Contributors = 93, Confidence = "Medium", Price = Sample(2124490, "silent-hill-2", 34.99m, 27.40m, 34.99m, 27.40m) },
        new() { Key = "steam:1817190", Tags = "Action · Open World · Superhero", Reviews = "Very Positive", ReviewPercent = 91, Reason = "Because you played Marvel's Spider-Man Remastered", Title = "Marvel's Spider-Man: Miles Morales", SteamAppId = 1817190, Year = 2022, Genre = "Action", Developer = "Insomniac Games, Nixxes", Publisher = "PlayStation Publishing",
            Description = "Miles Morales protects a snowed-in Harlem while learning what kind of Spider-Man he wants to be.", Installed = false, Pad = PadSupport.DualSenseFull,
            Engine = "Insomniac engine", Tech = ["DLSS 3", "FSR 2", "Ray tracing"], Expected = (108, 128, 118), Contributors = 112, Confidence = "High" },
        new() { Key = "steam:2183900", Tags = "Action · Co-op · Third-Person Shooter", Reviews = "Very Positive", ReviewPercent = 84, Reason = "Because you played HELLDIVERS 2", Title = "Warhammer 40,000: Space Marine 2", SteamAppId = 2183900, Year = 2024, Genre = "Action", Developer = "Saber Interactive", Publisher = "Focus Entertainment",
            Description = "Lieutenant Titus leads Ultramarines against Tyranid swarms across the Imperium.", Installed = false, Pad = PadSupport.Xbox,
            Engine = "Swarm", Tech = ["DLSS 3", "FSR 3"], Expected = (64, 80, 72), Contributors = 128, Confidence = "High", Price = Sample(2183900, "warhammer-40000-space-marine-2", 29.99m, 22.10m, 29.99m, 21.55m) },
        new() { Key = "steam:2379780", Tags = "Roguelike Deckbuilder · Card Game · Strategy", Reviews = "Overwhelmingly Positive", ReviewPercent = 97, Reason = "Because you played Hades", Title = "Balatro", SteamAppId = 2379780, Year = 2024, Genre = "Deckbuilder", Developer = "LocalThunk", Publisher = "Playstack",
            Description = "A poker-themed roguelike about building absurd hands with jokers that bend the rules.", Installed = false, Pad = PadSupport.Xbox,
            Engine = "LÖVE", Api = "OpenGL", Expected = (144, 240, 200), Contributors = 51, Confidence = "Medium", Price = Sample(2379780, "balatro", 9.99m, 7.12m, 9.99m, 7.12m) },
        new() { Key = "steam:1774580", Tags = "Action-Adventure · Souls-like · Sci-fi", Reviews = "Mostly Positive", ReviewPercent = 75, Reason = "Because you played Sekiro: Shadows Die Twice", Title = "STAR WARS Jedi: Survivor", SteamAppId = 1774580, Year = 2023, Genre = "Action adventure", Developer = "Respawn", Publisher = "Electronic Arts",
            Description = "Cal Kestis keeps one step ahead of the Empire as the galaxy darkens.", Installed = false, Pad = PadSupport.DualSense,
            Engine = "Unreal Engine 4", Tech = ["FSR 2", "Ray tracing"], Expected = null, Contributors = 3, Confidence = "" },
        new() { Key = "steam:2909400", Tags = "Action RPG · JRPG · Story Rich", Reviews = "Very Positive", ReviewPercent = 92, Reason = "Top rated Action RPG", Title = "FINAL FANTASY VII REBIRTH", SteamAppId = 2909400, Year = 2025, Genre = "Action RPG", Developer = "Square Enix", Publisher = "Square Enix",
            Description = "Cloud and his friends leave Midgar behind and follow Sephiroth across a vast world.", Installed = false, Pad = PadSupport.DualSenseFull,
            Engine = "Unreal Engine 4", Tech = ["DLSS 3", "HDR"], Expected = (78, 96, 88), Contributors = 66, Confidence = "Medium" },
        new() { Key = "steam:1971870", Tags = "Fighting · Martial Arts · Multiplayer", Reviews = "Mixed", ReviewPercent = 60, Reason = "", Title = "Mortal Kombat 1", SteamAppId = 1971870, Year = 2023, Genre = "Fighting", Developer = "NetherRealm", Publisher = "Warner Bros. Games",
            Description = "Liu Kang reshapes history in a rebooted timeline of the fighting series.", Installed = false, Pad = PadSupport.PlayStation,
            Engine = "Unreal Engine 4", Tech = ["60 fps cap"], Expected = (60, 60, 60), Contributors = 45, Confidence = "Medium" },
        new() { Key = "steam:1364780", Tags = "Fighting · Arcade · Multiplayer", Reviews = "Very Positive", ReviewPercent = 86, Reason = "", Title = "Street Fighter 6", SteamAppId = 1364780, Year = 2023, Genre = "Fighting", Developer = "Capcom", Publisher = "Capcom",
            Description = "World Tour, Battle Hub and Fighting Ground in one package, with modern and classic controls.", Installed = false, Pad = PadSupport.PlayStation,
            Engine = "RE Engine", Tech = ["60 fps cap"], Expected = (60, 60, 60), Contributors = 80, Confidence = "High" },
    ];

    public static List<HubSession> Sessions(IReadOnlyList<HubGame> games)
    {
        var random = new Random(4);
        double[] Frames(double avg, double jitter)
        {
            var f = new double[240];
            for (int i = 0; i < f.Length; i++)
            {
                f[i] = 1000 / avg + (random.NextDouble() - 0.5) * jitter;
                if (random.Next(60) == 0) f[i] += 6 + random.NextDouble() * 10;
            }
            return f;
        }
        HubGame G(string key) => games.First(g => g.Key == key);
        return
        [
            new(G("steam:1091500"), DateTime.Now.AddHours(-2), TimeSpan.FromMinutes(96), 86.2, 87, 64.1, 51.8, 97, 41, 9.6, 14.2, "High, RT Ultra", "2560x1440", "DLSS Quality", "Off", "581.15", "2.21", Frames(86, 1.6)),
            new(G("port:dantes"), DateTime.Now.AddHours(-12), TimeSpan.FromMinutes(48), 60.0, 60, 58.2, 55.1, 38, 22, 2.1, 6.4, "Native renderer", "2560x1440", "None", "Off", "581.15", "0.4.0-beta", Frames(60, 0.3)),
            new(G("steam:1245620"), DateTime.Now.AddDays(-1), TimeSpan.FromMinutes(131), 59.6, 60, 52.4, 41.0, 71, 35, 7.2, 12.8, "Maximum", "2560x1440", "None", "Off", "581.15", "1.16", Frames(60, 0.8)),
            new(G("steam:2215430"), DateTime.Now.AddDays(-2), TimeSpan.FromMinutes(74), 104.3, 105, 81.0, 66.5, 98, 46, 8.8, 13.9, "Very High", "2560x1440", "DLSS Quality", "Off", "581.15", "1053.0", Frames(104, 1.4)),
            new(G("steam:1091500"), DateTime.Now.AddDays(-3), TimeSpan.FromMinutes(58), 112.7, 114, 78.3, 60.2, 98, 52, 9.9, 14.5, "High, RT Ultra", "2560x1440", "DLSS Quality", "DLSS FG", "576.80", "2.21", Frames(112, 2.4)),
            new(G("steam:553850"), DateTime.Now.AddDays(-4), TimeSpan.FromMinutes(142), 71.4, 72, 48.3, 33.9, 82, 74, 7.9, 15.6, "High", "2560x1440", "None", "Off", "576.80", "1.002", Frames(71, 3.2)),
            new(G("rom:ps2-sotc"), DateTime.Now.AddDays(-18), TimeSpan.FromMinutes(40), 30.0, 30, 29.4, 28.9, 21, 18, 1.2, 4.2, "4x native, Vulkan", "2560x1440", "None", "Off", "576.80", "PCSX2 2.4", Frames(30, 0.2)),
        ];
    }

    public static List<CommunityResult> Community() =>
    [
        new("RTX 4070", "Ryzen 7 7800X3D", "1440p", "High, RT Ultra", "DLSS Quality", "Off", 86, 64, 41, "Your hardware"),
        new("RTX 4070", "Ryzen 5 7600", "1440p", "High, RT Ultra", "DLSS Quality", "Off", 82, 59, 33, "Same GPU"),
        new("RTX 4070", "Core i5-13600K", "1440p", "High", "DLSS Quality", "Off", 104, 77, 28, "Same GPU"),
        new("RTX 4070 SUPER", "Ryzen 7 7800X3D", "1440p", "High, RT Ultra", "DLSS Quality", "Off", 97, 71, 37, "Similar class"),
        new("RX 7800 XT", "Ryzen 7 7700X", "1440p", "High", "FSR Quality", "Off", 99, 70, 52, "Similar class"),
        new("RTX 4070", "Ryzen 7 7800X3D", "1440p", "High, RT Ultra", "DLSS Quality", "DLSS FG", 141, 96, 19, "Your hardware"),
        new("RTX 3080", "Ryzen 7 5800X3D", "1440p", "High", "DLSS Quality", "Off", 92, 66, 64, "Similar class"),
        new("RTX 4060 Laptop", "Core i7-13700H", "1080p", "Medium", "DLSS Balanced", "Off", 71, 50, 23, "Broader estimate"),
    ];

    public static HubGameConfig Settings()
    {
        const string file = @"C:\Users\Player\AppData\Local\CD Projekt Red\Cyberpunk 2077\UserSettings.json";
        var verified = ZerkSense5.GameConfig.SettingStatus.Verified;
        var inferred = ZerkSense5.GameConfig.SettingStatus.Inferred;
        List<ZerkSense5.GameConfig.GameSetting> settings =
        [
            new("Resolution", "2560 × 1440", verified, file, "Resolution", 0),
            new("Quality preset", "High", verified, file, "QualityPreset", 1),
            new("Display mode", "Fullscreen", verified, file, "WindowMode", 2),
            new("V-Sync", "Off", verified, file, "VSync", 3),
            new("Upscaler", "DLSS Quality", verified, file, "DLSS", 6),
            new("Frame generation", "Off", verified, file, "DLSSFrameGen", 7),
            new("Ray tracing", "Ultra", verified, file, "RayTracing", 8),
            new("Textures", "High", verified, file, "TextureQuality", 9),
            new("Shadows", "High", inferred, file, "CascadedShadowsResolution", 10),
            new("Volumetrics", "Ultra", inferred, file, "VolumetricFogResolution", 20),
        ];
        return new HubGameConfig(new ZerkSense5.GameConfig.ConfigReport(settings, [file], [], [file], 31, "PCGamingWiki"),
            "1080p Low @ 60FPS\nCore i7-6700 / Ryzen 5 1600\nGTX 1060 6 GB / RX 580 8 GB\n12 GB RAM · 70 GB SSD",
            "1440p High @ 60FPS\nCore i7-12700 / Ryzen 7 7800X3D\nRTX 2060 SUPER / RX 5700 XT\n16 GB RAM · 70 GB SSD");
    }

    public static List<HubSpec> Hardware() =>
    [
        new("", "Processor", "AMD Ryzen 7 7800X3D", "8 cores · 16 threads · 4.2-5.0 GHz"),
        new("", "Graphics", "NVIDIA GeForce RTX 4070", "12 GB GDDR6X · driver 581.15"),
        new("", "Memory", "32 GB DDR5", "6000 MT/s · 2 x 16 GB"),
        new("", "Motherboard", "ASUS TUF GAMING B650-PLUS", "AMD B650 chipset"),
        new("", "Windows", "Windows 11 Pro 25H2", "Build 26200 · HAGS on · Game Mode on"),
        new("", "Storage", "2 drives · 1.4 TB free", "Samsung 990 PRO 2 TB · WD Black SN850X 1 TB"),
        new("", "Display", "2560 x 1440 · 165 Hz", "HDR supported · G-SYNC compatible"),
        new("", "Controllers", "DualSense over Bluetooth", "85% · charging · virtual wired DualSense"),
    ];
}
