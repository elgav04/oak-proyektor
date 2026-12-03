-- Migracion 16: bucle opcional del video de fondo de una cancion (v20). Las migraciones publicadas NO se editan; la 15 (presentaciones) ya pudo aplicarse en bases de desarrollo.
--
-- Songs gana BackgroundLoop (1 = el video de fondo se repite; es el valor de siempre, asi que todas las canciones existentes conservan su comportamiento). Con 0 el video se
-- reproduce una vez y se queda en su ultimo fotograma. Solo tiene efecto con un fondo de video (de la biblioteca o por ruta); para imagen o color se ignora.

ALTER TABLE Songs ADD COLUMN BackgroundLoop INTEGER NOT NULL DEFAULT 1 CHECK (BackgroundLoop IN (0, 1));
