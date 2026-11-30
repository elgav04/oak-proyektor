-- Migración 15: presentaciones (docs/DISENO_PRESENTACIONES.md §4). Las migraciones publicadas (1 a 14) NO se editan.
--
-- 1) MediaItems se RECONSTRUYE: Kind admite 'DOCUMENT' (el ORIGINAL .ppt/.pptx/.pdf de una presentación, que se conserva para poder volver a convertirla) y nace Source
--    ('IMPORT' = lo importó el operador; 'PRESENTATION' = una diapositiva convertida o su original: oculto en la biblioteca). Todas las filas existentes pasan a 'IMPORT'.
-- 2) Presentations se RECONSTRUYE (el CHECK de SourceType no admitía 'PDF' ni 'PPT') con el original (SourceMediaId), su SHA-256, la resolución con la que se convirtió y los avisos.
--    Nadie escribía esta tabla hasta ahora; igualmente se copia TODO lo que haya.
-- 3) PresentationSlides gana MediaId (la imagen de la diapositiva, una fila de MediaItems; ON DELETE SET NULL: si desaparece, la diapositiva queda «faltante»). ImagePath y ContentJson
--    (migración 1) no se tocan.
-- 4) Los dos triggers de PlaylistItems (que nombran MediaItems y Presentations) se SUELTAN antes de reconstruir y se RECREAN AL FINAL con el texto EXACTO de la migración 14: SQLite falla
--    el RENAME ("error in trigger PlaylistItems_bu: no such table") si un trigger nombra una tabla que en ese instante no existe. PlaylistItems en sí NO se reconstruye (el tipo
--    PRESENTATION y su clave foránea ya existen desde la migración 14). El runner ya apaga foreign_keys FUERA de la transacción y comprueba foreign_key_check antes del COMMIT.
--    (Si una migración futura cambia esos triggers, la suya los recreará; esta no se edita.)
DROP TRIGGER PlaylistItems_bi;
DROP TRIGGER PlaylistItems_bu;

CREATE TABLE MediaItems_new (
    Id               INTEGER PRIMARY KEY,
    Kind             TEXT NOT NULL CHECK (Kind IN ('VIDEO', 'AUDIO', 'IMAGE', 'DOCUMENT')),
    Name             TEXT NOT NULL CHECK (length(Name) BETWEEN 1 AND 120),
    FolderId         INTEGER NULL REFERENCES MediaFolders (Id) ON DELETE SET NULL,
    OriginalFileName TEXT NOT NULL,
    Ext              TEXT NOT NULL,
    Bytes            INTEGER NOT NULL CHECK (Bytes > 0),
    Sha256           TEXT NOT NULL CHECK (length(Sha256) = 64),
    DurationMs       INTEGER NULL,
    Width            INTEGER NULL,
    Height           INTEGER NULL,
    Container        TEXT NULL,
    VideoCodec       TEXT NULL,
    AudioCodec       TEXT NULL,
    HasAudio         INTEGER NOT NULL DEFAULT 0 CHECK (HasAudio IN (0, 1)),
    Status           TEXT NOT NULL DEFAULT 'PENDING' CHECK (Status IN ('PENDING', 'OK', 'UNSUPPORTED', 'MISSING')),
    StatusCode       TEXT NULL,
    HasThumbnail     INTEGER NOT NULL DEFAULT 0 CHECK (HasThumbnail IN (0, 1)),
    Revision         INTEGER NOT NULL DEFAULT 1,
    CreatedAt        TEXT NOT NULL,
    UpdatedAt        TEXT NOT NULL,
    Source           TEXT NOT NULL DEFAULT 'IMPORT' CHECK (Source IN ('IMPORT', 'PRESENTATION'))
);
INSERT INTO MediaItems_new (Id, Kind, Name, FolderId, OriginalFileName, Ext, Bytes, Sha256, DurationMs, Width, Height, Container, VideoCodec, AudioCodec, HasAudio, Status, StatusCode, HasThumbnail, Revision, CreatedAt, UpdatedAt)
SELECT Id, Kind, Name, FolderId, OriginalFileName, Ext, Bytes, Sha256, DurationMs, Width, Height, Container, VideoCodec, AudioCodec, HasAudio, Status, StatusCode, HasThumbnail, Revision, CreatedAt, UpdatedAt FROM MediaItems;
DROP TABLE MediaItems;
ALTER TABLE MediaItems_new RENAME TO MediaItems;
CREATE UNIQUE INDEX IX_MediaItems_Sha256 ON MediaItems (Sha256);
CREATE INDEX IX_MediaItems_Folder_Name ON MediaItems (FolderId, Name COLLATE NOCASE);
CREATE INDEX IX_MediaItems_Kind ON MediaItems (Kind);
CREATE INDEX IX_MediaItems_Source ON MediaItems (Source) WHERE Source <> 'IMPORT';

CREATE TABLE Presentations_new (
    Id               INTEGER PRIMARY KEY,
    Title            TEXT NOT NULL CHECK (length(Title) BETWEEN 1 AND 120),
    SourceType       TEXT NOT NULL CHECK (SourceType IN ('CUSTOM', 'PDF', 'PPT', 'PPTX')),
    SourceMediaId    INTEGER NULL REFERENCES MediaItems (Id) ON DELETE SET NULL,
    SourceSha256     TEXT NULL CHECK (SourceSha256 IS NULL OR length(SourceSha256) = 64),
    OriginalFileName TEXT NULL,
    SourceBytes      INTEGER NULL,
    SlideCount       INTEGER NOT NULL DEFAULT 0 CHECK (SlideCount >= 0),
    SkippedHidden    INTEGER NOT NULL DEFAULT 0,
    LongSidePx       INTEGER NOT NULL DEFAULT 1920,
    Revision         INTEGER NOT NULL DEFAULT 1,
    CreatedAt        TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    UpdatedAt        TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
INSERT INTO Presentations_new (Id, Title, SourceType, CreatedAt, UpdatedAt) SELECT Id, substr(Title, 1, 120), SourceType, CreatedAt, CreatedAt FROM Presentations;
DROP TABLE Presentations;
ALTER TABLE Presentations_new RENAME TO Presentations;
CREATE UNIQUE INDEX IX_Presentations_SourceSha256 ON Presentations (SourceSha256) WHERE SourceSha256 IS NOT NULL;
CREATE INDEX IX_Presentations_Title ON Presentations (Title COLLATE NOCASE);

ALTER TABLE PresentationSlides ADD COLUMN MediaId INTEGER NULL REFERENCES MediaItems (Id) ON DELETE SET NULL;
CREATE UNIQUE INDEX IX_PresentationSlides_Unique ON PresentationSlides (PresentationId, SlideIndex);
CREATE INDEX IX_PresentationSlides_MediaId ON PresentationSlides (MediaId) WHERE MediaId IS NOT NULL;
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

