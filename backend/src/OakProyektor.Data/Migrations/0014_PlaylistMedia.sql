-- Migración 14: elementos de medio en las listas de culto y fondo de canción desde la biblioteca de medios (docs/DISENO_MEDIOS.md §5). Las migraciones publicadas (1 a 13) NO se editan.
--
-- 1) PlaylistItems se RECONSTRUYE (el CHECK de ItemType y la forma cambian; patrón de las migraciones 3, 4 y 11): nuevo tipo 'MEDIA' (un video o un audio de la biblioteca) con
--    MediaId (clave foránea real, ON DELETE SET NULL: si el medio se borra el elemento NO desaparece, queda «faltante» con su título), MediaStartMode (PLAY = arranca solo al activarlo,
--    READY = queda cargado en pausa esperando ▶), MediaOnEnd (BACK = vuelve a lo anterior, STAY = se queda, NEXT = sigue con el siguiente elemento; lo decide el PANEL: con el panel
--    congelado se queda) y MediaLoop. Se copian TODOS los elementos existentes sin cambiar nada (canciones faltantes incluidas).
-- 2) Songs gana BackgroundMediaId (nulo = sin fondo de la biblioteca; ON DELETE SET NULL). El fondo anterior por ruta (BackgroundKind/Path/Color/Muted) NO se toca ni se convierte: quien lo
--    tenga lo conserva y puede cambiarlo al de la biblioteca cuando quiera.
--    El runner ya apaga foreign_keys FUERA de la transacción y comprueba foreign_key_check antes del COMMIT.

ALTER TABLE Songs ADD COLUMN BackgroundMediaId INTEGER REFERENCES MediaItems(Id) ON DELETE SET NULL;

CREATE TABLE PlaylistItems_new (
    Id                INTEGER PRIMARY KEY,
    PlaylistId        INTEGER NOT NULL REFERENCES Playlists(Id) ON DELETE CASCADE,
    SequenceIndex     INTEGER NOT NULL,
    ItemType          TEXT NOT NULL CHECK (ItemType IN ('SONG', 'PRESENTATION', 'PASSAGE', 'NOTE', 'MEDIA')),
    Title             TEXT NOT NULL,
    SongId            INTEGER REFERENCES Songs(Id) ON DELETE SET NULL,
    PresentationId    INTEGER REFERENCES Presentations(Id) ON DELETE SET NULL,
    BookNumber        INTEGER,
    Chapter           INTEGER,
    VerseStart        INTEGER,
    VerseEnd          INTEGER,
    BibleAbbreviation TEXT,
    Note              TEXT,
    ClearOnActivate   INTEGER NOT NULL DEFAULT 0 CHECK (ClearOnActivate IN (0, 1)),
    -- Solo para MEDIA.
    MediaId           INTEGER REFERENCES MediaItems(Id) ON DELETE SET NULL,
    MediaStartMode    TEXT CHECK (MediaStartMode IS NULL OR MediaStartMode IN ('PLAY', 'READY')),
    MediaOnEnd        TEXT CHECK (MediaOnEnd IS NULL OR MediaOnEnd IN ('BACK', 'STAY', 'NEXT')),
    MediaLoop         INTEGER NOT NULL DEFAULT 0 CHECK (MediaLoop IN (0, 1)),
    ItemRefId         INTEGER GENERATED ALWAYS AS (COALESCE(SongId, PresentationId, MediaId)) VIRTUAL,
    -- 1 si la canción, la presentación o el medio ya no existen. Un pasaje o una nota NUNCA están «faltantes».
    IsMissing         INTEGER GENERATED ALWAYS AS (
                          CASE ItemType WHEN 'SONG' THEN SongId IS NULL WHEN 'PRESENTATION' THEN PresentationId IS NULL WHEN 'MEDIA' THEN MediaId IS NULL ELSE 0 END
                      ) VIRTUAL,
    CONSTRAINT CK_PlaylistItems_Shape CHECK (
        (ItemType = 'SONG'         AND PresentationId IS NULL AND BookNumber IS NULL AND Chapter IS NULL AND VerseStart IS NULL
                                   AND VerseEnd IS NULL AND BibleAbbreviation IS NULL AND Note IS NULL AND ClearOnActivate = 0
                                   AND MediaId IS NULL AND MediaStartMode IS NULL AND MediaOnEnd IS NULL AND MediaLoop = 0) OR
        (ItemType = 'PRESENTATION' AND SongId IS NULL AND BookNumber IS NULL AND Chapter IS NULL AND VerseStart IS NULL
                                   AND VerseEnd IS NULL AND BibleAbbreviation IS NULL AND Note IS NULL AND ClearOnActivate = 0
                                   AND MediaId IS NULL AND MediaStartMode IS NULL AND MediaOnEnd IS NULL AND MediaLoop = 0) OR
        (ItemType = 'PASSAGE'      AND SongId IS NULL AND PresentationId IS NULL AND Note IS NULL AND ClearOnActivate = 0
                                   AND MediaId IS NULL AND MediaStartMode IS NULL AND MediaOnEnd IS NULL AND MediaLoop = 0
                                   AND BookNumber IS NOT NULL AND Chapter IS NOT NULL AND VerseStart IS NOT NULL
                                   AND BookNumber BETWEEN 1 AND 66 AND Chapter >= 1 AND VerseStart >= 1
                                   AND (VerseEnd IS NULL OR VerseEnd >= VerseStart)
                                   AND BibleAbbreviation IS NOT NULL AND length(trim(BibleAbbreviation)) > 0) OR
        (ItemType = 'NOTE'         AND SongId IS NULL AND PresentationId IS NULL AND BookNumber IS NULL AND Chapter IS NULL AND VerseStart IS NULL
                                   AND VerseEnd IS NULL AND BibleAbbreviation IS NULL AND length(trim(Title)) > 0
                                   AND MediaId IS NULL AND MediaStartMode IS NULL AND MediaOnEnd IS NULL AND MediaLoop = 0) OR
        (ItemType = 'MEDIA'        AND SongId IS NULL AND PresentationId IS NULL AND BookNumber IS NULL AND Chapter IS NULL AND VerseStart IS NULL
                                   AND VerseEnd IS NULL AND BibleAbbreviation IS NULL AND Note IS NULL AND ClearOnActivate = 0
                                   AND MediaStartMode IS NOT NULL AND MediaOnEnd IS NOT NULL AND length(trim(Title)) > 0)
    )
);

-- Copia de TODOS los elementos existentes tal cual (los faltantes, con SongId NULL, también: el trigger BEFORE INSERT se crea DESPUÉS de copiar).
INSERT INTO PlaylistItems_new (Id, PlaylistId, SequenceIndex, ItemType, Title, SongId, PresentationId, BookNumber, Chapter, VerseStart, VerseEnd, BibleAbbreviation, Note, ClearOnActivate)
SELECT Id, PlaylistId, SequenceIndex, ItemType, Title, SongId, PresentationId, BookNumber, Chapter, VerseStart, VerseEnd, BibleAbbreviation, Note, ClearOnActivate
FROM PlaylistItems;

DROP TABLE PlaylistItems;                              -- se lleva sus índices y sus triggers
ALTER TABLE PlaylistItems_new RENAME TO PlaylistItems;

CREATE INDEX IX_PlaylistItems_PlaylistId_SequenceIndex ON PlaylistItems (PlaylistId, SequenceIndex);
CREATE INDEX IX_PlaylistItems_SongId ON PlaylistItems (SongId) WHERE SongId IS NOT NULL;
CREATE INDEX IX_PlaylistItems_PresentationId ON PlaylistItems (PresentationId) WHERE PresentationId IS NOT NULL;
CREATE INDEX IX_PlaylistItems_MediaId ON PlaylistItems (MediaId) WHERE MediaId IS NOT NULL;

-- Mismas garantías de las migraciones 4 y 11: «faltante» solo nace de BORRAR el registro, nunca de crear o desvincular a mano.
CREATE TRIGGER PlaylistItems_bi BEFORE INSERT ON PlaylistItems
WHEN (NEW.ItemType = 'SONG' AND NEW.SongId IS NULL)
  OR (NEW.ItemType = 'PRESENTATION' AND NEW.PresentationId IS NULL)
  OR (NEW.ItemType = 'MEDIA' AND NEW.MediaId IS NULL)
BEGIN
    SELECT RAISE(ABORT, 'Un elemento nuevo del servicio debe referenciar un registro existente');
END;

CREATE TRIGGER PlaylistItems_bu BEFORE UPDATE OF SongId, PresentationId, MediaId, ItemType ON PlaylistItems
WHEN (OLD.SongId IS NOT NULL AND NEW.SongId IS NULL AND EXISTS (SELECT 1 FROM Songs WHERE Id = OLD.SongId))
  OR (OLD.PresentationId IS NOT NULL AND NEW.PresentationId IS NULL AND EXISTS (SELECT 1 FROM Presentations WHERE Id = OLD.PresentationId))
  OR (OLD.MediaId IS NOT NULL AND NEW.MediaId IS NULL AND EXISTS (SELECT 1 FROM MediaItems WHERE Id = OLD.MediaId))
  OR (NEW.ItemType <> OLD.ItemType AND ((NEW.ItemType = 'SONG' AND NEW.SongId IS NULL) OR (NEW.ItemType = 'PRESENTATION' AND NEW.PresentationId IS NULL) OR (NEW.ItemType = 'MEDIA' AND NEW.MediaId IS NULL)))
BEGIN
    SELECT RAISE(ABORT, 'Un elemento del servicio solo queda faltante al borrar su registro; no se puede desvincular a mano');
END;
