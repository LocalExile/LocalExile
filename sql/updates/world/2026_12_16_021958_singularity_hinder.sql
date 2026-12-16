-- Singularity: "Nearby Enemies are Hindered, with 25% reduced Movement Speed". A Hinder like any other (is_hindered), within 3.5 metres:
-- the client's own aura template of it (BuffTemplates, BuffDefinitions hinder_aura) has radius 35.
UPDATE fx_rule_do
   SET args = '{"bundle":{"name":"Singularity Hinder","stats":{"base_movement_velocity_+%":{"from":"roll"},"is_hindered":1}}}',
       target_args = '{"radius":35}'
 WHERE rule = 'singularity_hinder_nearby' AND ord = 0;
