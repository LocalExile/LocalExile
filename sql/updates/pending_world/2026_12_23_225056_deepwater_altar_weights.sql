-- Allflame: the Offerings to the Brine King (Modules/Core/Content/Deepwater/DeepwaterAltars.cs).
-- Server policy, all guesses: client data gives no placement or spawn weight for the altars.
INSERT INTO system_settings (key, value) VALUES
('deepwater_weight_altar_offering', 1),
('deepwater_weight_altar_of_the_deep', 1)
ON CONFLICT(key) DO NOTHING;
