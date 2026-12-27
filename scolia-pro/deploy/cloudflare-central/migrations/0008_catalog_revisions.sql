-- Révision commune aux deux projections, y compris les noms de section.
CREATE TABLE cloud_catalog_revisions (
  school_id TEXT PRIMARY KEY NOT NULL,
  revision INTEGER NOT NULL CHECK (revision > 0)
);

CREATE TRIGGER catalog_academic_years_insert AFTER INSERT ON cloud_academic_years
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_academic_years_update AFTER UPDATE ON cloud_academic_years
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1 WHERE OLD.school_id <> NEW.school_id
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_academic_years_delete AFTER DELETE ON cloud_academic_years
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_academic_periods_insert AFTER INSERT ON cloud_academic_periods
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_academic_periods_update AFTER UPDATE ON cloud_academic_periods
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1 WHERE OLD.school_id <> NEW.school_id
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_academic_periods_delete AFTER DELETE ON cloud_academic_periods
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_promotions_insert AFTER INSERT ON cloud_promotions
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_promotions_update AFTER UPDATE ON cloud_promotions
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1 WHERE OLD.school_id <> NEW.school_id
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_promotions_delete AFTER DELETE ON cloud_promotions
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_sections_insert AFTER INSERT ON cloud_sections
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_sections_update AFTER UPDATE ON cloud_sections
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT NEW.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1 WHERE OLD.school_id <> NEW.school_id
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;

CREATE TRIGGER catalog_sections_delete AFTER DELETE ON cloud_sections
BEGIN
  INSERT INTO cloud_catalog_revisions(school_id, revision)
  SELECT OLD.school_id, 1
  ON CONFLICT(school_id) DO UPDATE SET revision = revision + 1;
END;
