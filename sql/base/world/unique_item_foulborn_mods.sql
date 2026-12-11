-- Foulborn (mutated) modifiers: on a Foulborn copy of the unique called name, foulborn_mod (a MutatedUnique* Mods Id)
-- replaces original_mod. An original with several rows takes one of them.
CREATE TABLE unique_item_foulborn_mods (
    name TEXT NOT NULL,
    original_mod TEXT NOT NULL,
    foulborn_mod TEXT NOT NULL,
    PRIMARY KEY (name, original_mod, foulborn_mod)
) STRICT;
