-- The Allflame seabed's monster-spawning objects (Modules/Core/Content/Deepwater/DeepwaterSpawners.cs): crab eggs, graves
-- and drowned barrels. Server policy, guesses: no room file places them and the client data gives no frequency or trigger
-- distance. The chance is percent per cell of a run for one such object; the radius is the distance in cells from it at
-- which a player in the light triggers it.
INSERT INTO system_settings (key, value) VALUES
('deepwater_seabed_spawner_chance', 35),
('deepwater_seabed_spawner_radius', 20)
ON CONFLICT(key) DO NOTHING;
