-- Run with psql -X -d EXPLICIT_DATABASE -f backfill.sql. Never run on API startup.
\set ON_ERROR_STOP on
SET TIME ZONE 'UTC';
SELECT pg_advisory_lock(75036342, 1);
\ir schema.sql
\if :{?end_utc}
\else
SELECT date_trunc('minute', now()) AS end_utc \gset
\endif

-- A seeded, smoothly interpolated price component. Multiple time scales give
-- distinct regimes, intraday swings and minute noise without unbounded drift.
CREATE FUNCTION pg_temp.noise(n bigint, seed bigint) RETURNS double precision
LANGUAGE sql IMMUTABLE STRICT AS $$
 SELECT hashint8(n + 1000000007 * seed)::double precision / 2147483648
$$;
CREATE FUNCTION pg_temp.wave(n bigint, seed bigint, width integer) RETURNS double precision
LANGUAGE sql IMMUTABLE STRICT AS $$
 SELECT pg_temp.noise(n / width,seed) * (1 - (n % width)::float8 / width)
      + pg_temp.noise(n / width + 1,seed) * ((n % width)::float8 / width)
$$;
CREATE FUNCTION pg_temp.price(n bigint, seed bigint, anchor double precision) RETURNS numeric
LANGUAGE sql IMMUTABLE STRICT AS $$
 SELECT greatest(0.01,round((anchor * (1 + 0.26 * pg_temp.wave(n,seed,20160)
   + 0.08 * pg_temp.wave(n,seed,720) + 0.018 * pg_temp.wave(n,seed,29)
   + 0.0016 * pg_temp.noise(n,seed)))::numeric,2))
$$;

CREATE PROCEDURE pg_temp.publish(finish timestamptz) LANGUAGE plpgsql AS $$
DECLARE
    first_minute timestamptz := finish - interval '2 years';
    s record; p demo_history.publication; chunk timestamptz; stop_at timestamptz;
BEGIN
    IF finish IS NULL OR NOT isfinite(finish) OR finish <> date_trunc('minute',finish) OR finish > now() THEN
        RAISE EXCEPTION 'end_utc must be a completed minute boundary';
    END IF;
    FOR s IN SELECT "Id" AS id,"CurrentPrice" AS price FROM public."Stocks" WHERE "IsActive" ORDER BY "Id" LOOP
        INSERT INTO demo_history.publication(stock_id,anchor) VALUES(s.id,s.price) ON CONFLICT DO NOTHING;
        SELECT * INTO STRICT p FROM demo_history.publication WHERE stock_id=s.id;
        IF p.end_utc > finish THEN RAISE EXCEPTION 'Cannot rewind published coverage'; END IF;
        chunk := greatest(first_minute,p.end_utc);
        WHILE chunk < finish LOOP
            stop_at := least(finish,chunk + interval '7 days');
            WITH ticks AS MATERIALIZED (
                SELECT at, extract(epoch FROM at)::bigint / 60 AS n FROM generate_series(chunk - interval '1 minute',stop_at - interval '1 minute',interval '1 minute') at
            ), prices AS MATERIALIZED (
                SELECT *,pg_temp.price(n,s.id,p.anchor) AS c FROM ticks
            ), bars AS (
                SELECT *,lag(c) OVER (ORDER BY at) AS o,pg_temp.noise(n,-s.id) AS spread FROM prices
            ) INSERT INTO demo_history.minute(stock_id,at,o,h,l,c,v)
            SELECT s.id,at,o,greatest(o,c)+round((p.anchor * 0.001 * abs(spread))::numeric,2),
                greatest(0.01,least(o,c)-round((p.anchor * 0.001 * abs(pg_temp.noise(n+1,-s.id)))::numeric,2)),c,
                (10 + 140 * abs(spread) + 18000 * abs(c-o)/p.anchor + 50 * (1 + cos(n*2*pi()/1440)))::integer
            FROM bars WHERE o IS NOT NULL ORDER BY at ON CONFLICT DO NOTHING;
            INSERT INTO demo_history.day(stock_id,at,o,h,l,c,v)
            SELECT s.id,date_trunc('day',at),(array_agg(o ORDER BY at))[1],max(h),min(l),
                   (array_agg(c ORDER BY at DESC))[1],sum(v)
            FROM demo_history.minute WHERE stock_id=s.id AND at >= greatest(first_minute,date_trunc('day',chunk))
                AND at < date_trunc('day',stop_at)
            GROUP BY 2 HAVING count(*)=1440 ON CONFLICT DO NOTHING;
            COMMIT;
            chunk := stop_at;
        END LOOP;
        -- Readers see the previous complete range until all chunks are durable.
        IF p.end_utc IS DISTINCT FROM finish THEN
            DELETE FROM demo_history.day WHERE stock_id=s.id AND at<first_minute;
            UPDATE demo_history.publication SET start_utc=first_minute,end_utc=finish WHERE stock_id=s.id;
            COMMIT;
        END IF;
        LOOP
            DELETE FROM demo_history.minute WHERE stock_id=s.id AND at IN (
                SELECT at FROM demo_history.minute WHERE stock_id=s.id AND at<first_minute ORDER BY at LIMIT 10080);
            EXIT WHEN NOT FOUND;
            COMMIT;
        END LOOP;
    END LOOP;
END $$;
CALL pg_temp.publish(:'end_utc'::timestamptz);
SELECT pg_advisory_unlock(75036342, 1);
