-- Préparation du catalogue central, sans route d'écriture ni migration de données réelles.
-- L'année et ses périodes sont une projection du moteur scolaire existant.
-- Ne jamais utiliser ce catalogue pour valider des paiements avant migration des règles métier.
CREATE TABLE IF NOT EXISTS cloud_academic_years (
    school_id TEXT NOT NULL,
    id TEXT NOT NULL CHECK(length(id)=36),
    label TEXT NOT NULL CHECK(
        label GLOB '[0-9][0-9][0-9][0-9]-[0-9][0-9][0-9][0-9]'
        AND CAST(substr(label,1,4) AS INTEGER) BETWEEN 2000 AND 2199
        AND CAST(substr(label,6,4) AS INTEGER)=CAST(substr(label,1,4) AS INTEGER)+1),
    start_date TEXT NOT NULL CHECK(length(start_date)=10 AND date(start_date,'+0 days') IS NOT NULL AND date(start_date,'+0 days')=start_date),
    end_date TEXT NOT NULL CHECK(length(end_date)=10 AND date(end_date,'+0 days') IS NOT NULL AND date(end_date,'+0 days')=end_date AND end_date>=start_date),
    status TEXT NOT NULL CHECK(status IN ('Preparation','Open','Closed')),
    is_current INTEGER NOT NULL CHECK(is_current IN (0,1)),
    PRIMARY KEY(school_id,id),
    UNIQUE(school_id,label),
    FOREIGN KEY(school_id) REFERENCES cloud_schools(id) ON DELETE RESTRICT
);
CREATE UNIQUE INDEX IF NOT EXISTS cloud_one_current_academic_year
    ON cloud_academic_years(school_id) WHERE is_current=1;

CREATE TABLE IF NOT EXISTS cloud_academic_periods (
    school_id TEXT NOT NULL,
    id TEXT NOT NULL CHECK(length(id)=36),
    year_id TEXT NOT NULL,
    period_order INTEGER NOT NULL CHECK(period_order BETWEEN 1 AND 12),
    name TEXT NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 80),
    month INTEGER NOT NULL CHECK(month BETWEEN 1 AND 12),
    calendar_year INTEGER NOT NULL CHECK(calendar_year BETWEEN 2000 AND 2200),
    due_date TEXT NOT NULL CHECK(length(due_date)=10 AND date(due_date,'+0 days') IS NOT NULL AND date(due_date,'+0 days')=due_date),
    PRIMARY KEY(school_id,id),
    UNIQUE(school_id,year_id,period_order),
    UNIQUE(school_id,year_id,calendar_year,month),
    FOREIGN KEY(school_id,year_id) REFERENCES cloud_academic_years(school_id,id) ON DELETE RESTRICT
);
-- Les futurs imports doivent vérifier les périodes, les échéances et le
-- calendrier avec SchoolService. Le schéma seul ne remplace pas ce service.
