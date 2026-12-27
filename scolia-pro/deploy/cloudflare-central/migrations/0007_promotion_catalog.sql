-- Projection informative des promotions. Ne crée ni inscriptions ni frais.
CREATE TABLE IF NOT EXISTS cloud_promotions (
    school_id TEXT NOT NULL,
    id TEXT NOT NULL CHECK(length(id)=36 AND id=lower(id)),
    year_id TEXT NOT NULL,
    section_id TEXT,
    code TEXT NOT NULL CHECK(code GLOB '[A-Z0-9][A-Z0-9][A-Z0-9][A-Z0-9]'),
    name TEXT NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 120),
    level INTEGER NOT NULL CHECK(typeof(level)='integer'),
    capacity INTEGER CHECK(capacity IS NULL OR (typeof(capacity)='integer' AND capacity>0)),
    is_active INTEGER NOT NULL CHECK(is_active IN (0,1)),
    -- Références informatives aux catalogues encore non centralisés.
    school_cycle_id TEXT CHECK(school_cycle_id IS NULL OR length(school_cycle_id)=36),
    academic_unit_id TEXT CHECK(academic_unit_id IS NULL OR length(academic_unit_id)=36),
    next_promotion_code TEXT,
    PRIMARY KEY(school_id,id),
    UNIQUE(school_id,year_id,code),
    FOREIGN KEY(school_id,year_id) REFERENCES cloud_academic_years(school_id,id) ON DELETE RESTRICT,
    FOREIGN KEY(school_id,section_id) REFERENCES cloud_sections(school_id,id) ON DELETE RESTRICT
);
CREATE INDEX IF NOT EXISTS cloud_promotions_year_page
    ON cloud_promotions(school_id,year_id,id);
-- Les cycles et unités académiques restent des identifiants informatifs.
-- Les imports et toutes les mutations devront passer par SchoolService.
