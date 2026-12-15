BEGIN;
CREATE OR REPLACE VIEW institution_promotion_rules AS
 SELECT id AS institution_id,kind,
 CASE WHEN kind='ESU' THEN 'credits' ELSE 'percent' END AS metric,
 CASE WHEN kind IN ('ITM','IEM') THEN 60 WHEN kind='EPST' THEN 50 ELSE 45 END AS minimum,
 CASE WHEN kind='ESU' THEN 60 ELSE 100 END AS maximum,
 kind IN ('ITM','IEM') AS requires_all_courses,
 CASE WHEN kind IN ('ITM','IEM') THEN 50 ELSE NULL END AS course_pass_percent
 FROM institutions;
-- Eligibility combines the threshold and mandatory course-level success in ITM/IEM.
-- Unknown failures, invalid counts and incomplete records never yield eligibility.
CREATE OR REPLACE FUNCTION scolia_promotion_eligible(profile text, global_percent numeric, earned_credits numeric, offered_credits numeric, complete boolean, failed_courses integer)
RETURNS boolean LANGUAGE sql IMMUTABLE AS $eligibility$
 SELECT CASE
 WHEN complete IS DISTINCT FROM true THEN NULL
 WHEN profile IN ('ITM','IEM') AND (failed_courses IS NULL OR failed_courses<0) THEN NULL
 WHEN profile IN ('ITM','IEM') THEN scolia_promotion_threshold_met(profile,global_percent,earned_credits,offered_credits,complete) AND failed_courses=0
 ELSE scolia_promotion_threshold_met(profile,global_percent,earned_credits,offered_credits,complete)
 END
$eligibility$;
COMMIT;
