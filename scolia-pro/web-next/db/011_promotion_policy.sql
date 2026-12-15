BEGIN;
CREATE OR REPLACE VIEW institution_promotion_rules AS
 SELECT id AS institution_id,kind,
 CASE WHEN kind='ESU' THEN 'credits' ELSE 'percent' END AS metric,
 CASE WHEN kind IN ('ITM','IEM') THEN 60 WHEN kind='EPST' THEN 50 ELSE 45 END AS minimum,
 CASE WHEN kind='ESU' THEN 60 ELSE 100 END AS maximum
 FROM institutions;
-- A threshold test is not an official jury decision. Incomplete/invalid inputs remain unknown.
-- ESU input is credits actually acquired, never a conversion of the grade average.
CREATE OR REPLACE FUNCTION scolia_promotion_threshold_met(profile text, global_percent numeric, earned_credits numeric, offered_credits numeric, complete boolean)
RETURNS boolean LANGUAGE sql IMMUTABLE AS $policy$
 SELECT CASE
 WHEN complete IS DISTINCT FROM true THEN NULL
 WHEN profile IN ('ITM','IEM') AND global_percent BETWEEN 0 AND 100 THEN global_percent>=60
 WHEN profile='EPST' AND global_percent BETWEEN 0 AND 100 THEN global_percent>=50
 WHEN profile='ESU' AND offered_credits=60 AND earned_credits BETWEEN 0 AND offered_credits THEN earned_credits>=45
 ELSE NULL END
$policy$;
COMMIT;
