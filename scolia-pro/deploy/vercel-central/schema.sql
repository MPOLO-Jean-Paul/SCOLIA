CREATE TABLE cloud_http_rate_limits (
    scope TEXT NOT NULL,
    subject TEXT NOT NULL,
    window INTEGER NOT NULL,
    hits INTEGER NOT NULL CHECK (hits >= 1),
    PRIMARY KEY (scope, subject)
);

CREATE INDEX cloud_http_rate_limits_window ON cloud_http_rate_limits(window);

CREATE TRIGGER cloud_http_rate_limits_expire
AFTER INSERT ON cloud_http_rate_limits
BEGIN
    DELETE FROM cloud_http_rate_limits WHERE rowid IN (
        SELECT rowid FROM cloud_http_rate_limits
        WHERE window < NEW.window - 60 ORDER BY window LIMIT 32
    );
END;

CREATE TABLE scolia_vercel_schema (version INTEGER PRIMARY KEY);
INSERT INTO scolia_vercel_schema VALUES (1);
