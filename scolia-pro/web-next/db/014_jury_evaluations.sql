BEGIN;
ALTER TABLE courses DROP CONSTRAINT IF EXISTS courses_semester_check;
ALTER TABLE courses ADD CONSTRAINT courses_semester_check CHECK(semester IN ('S1','S2','Annuel','JuryEpreuve','JuryBloc'));
ALTER TABLE course_marks DROP CONSTRAINT IF EXISTS course_marks_kind_check;
ALTER TABLE course_marks ADD CONSTRAINT course_marks_kind_check CHECK(kind IN ('S1','S2','Appui','Jury'));
ALTER TABLE mark_submissions DROP CONSTRAINT IF EXISTS mark_submissions_kind_check;
ALTER TABLE mark_submissions ADD CONSTRAINT mark_submissions_kind_check CHECK(kind IN ('S1','S2','Appui','Jury'));
COMMIT;
