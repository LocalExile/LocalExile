INSERT INTO fx_triggers (id, built, origin, note)
VALUES ('kill_after_recovery', 1, 'Phasing on Kill',
        'The player survived life loss and recovery on this kill. Uses the original kill event and area random stream.');

UPDATE fx_rule_when SET trigger = 'kill_after_recovery' WHERE rule = 'phasing_on_kill' AND trigger = 'kill';
UPDATE fx_rules SET position = 1 WHERE id = 'phasing_on_kill' AND position IS NULL
    AND EXISTS (SELECT 1 FROM fx_rule_when WHERE rule = 'phasing_on_kill' AND trigger = 'kill_after_recovery');
UPDATE fx_rule_if SET args = json_set(args, '$.roll', 'integer_percent')
WHERE rule = 'phasing_on_kill' AND condition = 'chance' AND json_type(args, '$.roll') IS NULL;

UPDATE fx_conditions SET takes = 'percent: a value; roll: optional integer_percent',
    note = 'integer_percent draws Next(100) whenever chance is positive, including at 100%. The default draws a fraction at chances below 100%.'
WHERE id = 'chance';
