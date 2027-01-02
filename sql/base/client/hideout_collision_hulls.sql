-- Generated table hideout_collision_hulls (new in 3.29.3c); its rows come from sql/updates/client/. Written by scripts/dev/client-sql.ps1.
CREATE TABLE "hideout_collision_hulls" (
    "_row" INTEGER PRIMARY KEY,
    "model" TEXT,
    "ord" INTEGER,
    "layer" INTEGER,
    "kind" TEXT,
    "coords" JSON
);
