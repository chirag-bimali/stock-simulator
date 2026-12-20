-- Additive, chart-only objects. No EF migration or exchange table writes.
BEGIN;
CREATE SCHEMA IF NOT EXISTS demo_history;
CREATE TABLE IF NOT EXISTS demo_history.publication (
    stock_id integer PRIMARY KEY REFERENCES public."Stocks"("Id"),
    anchor double precision NOT NULL CHECK (anchor > 0),
    start_utc timestamptz, end_utc timestamptz,
    CHECK ((start_utc IS NULL) = (end_utc IS NULL) AND start_utc < end_utc)
);
CREATE TABLE IF NOT EXISTS demo_history.minute (
    stock_id integer NOT NULL REFERENCES demo_history.publication(stock_id),
    at timestamptz NOT NULL,
    o numeric NOT NULL, h numeric NOT NULL, l numeric NOT NULL, c numeric NOT NULL,
    v integer NOT NULL CHECK (v > 0),
    PRIMARY KEY (stock_id, at),
    CHECK (l > 0 AND l <= least(o,c) AND h >= greatest(o,c))
);
-- Derived only from complete UTC days; partial day edges always use minutes.
CREATE TABLE IF NOT EXISTS demo_history.day (
    stock_id integer NOT NULL REFERENCES demo_history.publication(stock_id),
    at timestamptz NOT NULL,
    o numeric NOT NULL, h numeric NOT NULL, l numeric NOT NULL, c numeric NOT NULL,
    v bigint NOT NULL,
    PRIMARY KEY (stock_id, at)
);
COMMIT;
