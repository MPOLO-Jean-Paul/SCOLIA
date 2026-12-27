-- Le journal de création, le calendrier et l'accusé sont engagés ensemble.
CREATE TABLE cloud_academic_year_creations (
    school_id TEXT NOT NULL,
    operation_id TEXT NOT NULL CHECK(length(operation_id)=36),
    actor_user_id TEXT NOT NULL,
    device_id TEXT NOT NULL,
    label TEXT NOT NULL,
    start_month INTEGER NOT NULL CHECK(start_month BETWEEN 1 AND 12),
    end_month INTEGER NOT NULL CHECK(end_month BETWEEN 1 AND 12),
    last_on_time_day INTEGER NOT NULL CHECK(last_on_time_day BETWEEN 1 AND 28),
    request_sha256 TEXT NOT NULL CHECK(length(request_sha256)=64),
    PRIMARY KEY(school_id,operation_id),
    FOREIGN KEY(school_id,device_id,actor_user_id) REFERENCES cloud_devices(school_id,id,user_id)
);

CREATE TRIGGER cloud_academic_year_created
AFTER INSERT ON cloud_academic_year_creations
BEGIN
    INSERT INTO cloud_academic_years(school_id,id,label,start_date,end_date,status,is_current)
    SELECT NEW.school_id,NEW.operation_id,NEW.label,start_date,
        date(start_date,printf('+%d months',(NEW.end_month-NEW.start_month+12)%12+1),'-1 day'),
        'Open',NOT EXISTS (SELECT 1 FROM cloud_academic_years WHERE school_id=NEW.school_id AND is_current=1)
    FROM (SELECT printf('%s-%02d-01',substr(NEW.label,1,4),NEW.start_month) AS start_date);

    INSERT INTO cloud_academic_periods(school_id,id,year_id,period_order,name,month,calendar_year,due_date)
    WITH RECURSIVE months(position, starts) AS (
        SELECT 1,printf('%s-%02d-01',substr(NEW.label,1,4),NEW.start_month)
        UNION ALL SELECT position+1,date(starts,'+1 month')
        FROM months WHERE position <= (NEW.end_month-NEW.start_month+12)%12
    ),
    dated AS (
        SELECT position,starts,CAST(strftime('%m',starts) AS INTEGER) AS month FROM months
    )
    SELECT NEW.school_id,
        lower(hex(randomblob(4))||'-'||hex(randomblob(2))||'-4'||substr(hex(randomblob(2)),2)||
            '-8'||substr(hex(randomblob(2)),2)||'-'||hex(randomblob(6))),
        NEW.operation_id,position,
        CASE month
            WHEN 1 THEN 'Janvier' WHEN 2 THEN 'Février' WHEN 3 THEN 'Mars'
            WHEN 4 THEN 'Avril' WHEN 5 THEN 'Mai' WHEN 6 THEN 'Juin'
            WHEN 7 THEN 'Juillet' WHEN 8 THEN 'Août' WHEN 9 THEN 'Septembre'
            WHEN 10 THEN 'Octobre' WHEN 11 THEN 'Novembre' WHEN 12 THEN 'Décembre'
        END,
        month,CAST(strftime('%Y',starts) AS INTEGER),
        date(starts,'+1 month',printf('+%d days',NEW.last_on_time_day))
    FROM dated;

    INSERT INTO cloud_operations(
        school_id,operation_id,actor_user_id,device_id,operation_kind,request_sha256,outcome,settled_at)
    VALUES(NEW.school_id,NEW.operation_id,NEW.actor_user_id,NEW.device_id,'academic_year_create',
        NEW.request_sha256,'applied',unixepoch());

    INSERT INTO cloud_change_log(school_id,operation_id,entity_kind,entity_id,change_kind,payload_sha256)
    VALUES(NEW.school_id,NEW.operation_id,'academic_year',NEW.operation_id,'upsert',NEW.request_sha256);
END;

CREATE TRIGGER cloud_academic_year_creation_no_update BEFORE UPDATE ON cloud_academic_year_creations
BEGIN SELECT RAISE(ABORT,'cloud_academic_year_creation_immutable'); END;

CREATE TRIGGER cloud_academic_year_creation_no_delete BEFORE DELETE ON cloud_academic_year_creations
BEGIN SELECT RAISE(ABORT,'cloud_academic_year_creation_immutable'); END;
