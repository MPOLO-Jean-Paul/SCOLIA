BEGIN;
ALTER TABLE accounts DROP CONSTRAINT accounts_role_check;
ALTER TABLE accounts ADD CONSTRAINT accounts_role_check CHECK(role IN ('admin','secretary','accountant','teacher','promoter','staff'));
ALTER TABLE invitations DROP CONSTRAINT invitations_role_check;
ALTER TABLE invitations ADD CONSTRAINT invitations_role_check CHECK(role IN ('admin','secretary','accountant','teacher','promoter','staff'));
CREATE TABLE staff_geofences (
 institution_id uuid PRIMARY KEY REFERENCES institutions(id),latitude double precision NOT NULL CHECK(latitude BETWEEN -90 AND 90),
 longitude double precision NOT NULL CHECK(longitude BETWEEN -180 AND 180),radius_m int NOT NULL CHECK(radius_m BETWEEN 15 AND 50),
 center_accuracy_m double precision NOT NULL CHECK(center_accuracy_m>0 AND center_accuracy_m<=15 AND center_accuracy_m<=radius_m/3.0),
 revision int NOT NULL DEFAULT 1 CHECK(revision>0),configured_by uuid NOT NULL,configured_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 FOREIGN KEY(institution_id,configured_by) REFERENCES accounts(institution_id,id)
);
ALTER TABLE staff_attendance_marks DROP CONSTRAINT staff_attendance_marks_kind_check;
ALTER TABLE staff_attendance_marks ADD CONSTRAINT staff_attendance_marks_kind_check CHECK(kind IN ('Entree','Sortie','Absent'));
ALTER TABLE staff_attendance_marks ADD COLUMN geo_distance_m double precision,ADD COLUMN geo_accuracy_m double precision,ADD COLUMN geo_center_accuracy_m double precision,ADD COLUMN geo_radius_m int,ADD COLUMN geo_revision int;
ALTER TABLE staff_attendance_marks ADD CONSTRAINT staff_attendance_geo_proof_check CHECK(
 (geo_distance_m IS NULL AND geo_accuracy_m IS NULL AND geo_center_accuracy_m IS NULL AND geo_radius_m IS NULL AND geo_revision IS NULL AND kind<>'Absent')
 OR (geo_distance_m IS NOT NULL AND geo_accuracy_m IS NOT NULL AND geo_center_accuracy_m IS NOT NULL AND geo_radius_m IS NOT NULL AND geo_revision IS NOT NULL
 AND kind IN ('Entree','Absent') AND geo_distance_m>=0 AND geo_accuracy_m>0 AND geo_center_accuracy_m>0 AND geo_radius_m BETWEEN 15 AND 50 AND geo_revision>0 AND geo_distance_m+geo_accuracy_m+geo_center_accuracy_m<=geo_radius_m)
);
CREATE UNIQUE INDEX staff_one_daily_geo_declaration ON staff_attendance_marks(institution_id,staff_id,day) WHERE geo_revision IS NOT NULL;
COMMIT;
