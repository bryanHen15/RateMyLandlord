-- Building Rater: shared reviews on Supabase.
-- Run once in the Supabase SQL editor, then turn on Authentication → Providers → Anonymous sign-ins.
-- Each app install signs in anonymously. Row-level security below means people can read visible
-- reviews, and can only write, edit or delete their own. Verification and moderation columns can
-- only be changed from the dashboard or with the service_role key (never ship that key in the app).

create table if not exists public.properties (
    address_key text primary key,                -- lower-case, punctuation-free address (PropertyStore.AddressKey)
    address     text not null check (length(address) between 3 and 200),
    landlord    text not null check (length(landlord) between 1 and 200),
    created_by  uuid default auth.uid() references auth.users (id) on delete set null,
    created_at  timestamptz not null default now()
);

create table if not exists public.reviews (
    id               uuid primary key,
    property_key     text not null references public.properties (address_key) on delete cascade,
    author_id        uuid not null default auth.uid() references auth.users (id) on delete cascade,
    maintenance      smallint not null check (maintenance between 1 and 5),
    communication    smallint not null check (communication between 1 and 5),
    habitability     smallint not null check (habitability between 1 and 5),
    lease_fairness   smallint not null check (lease_fairness between 1 and 5),
    pros             text not null default '' check (length(pros) <= 4000),
    cons             text not null default '' check (length(cons) <= 4000),
    tenancy_status   text not null default 'Unspecified',
    tags             text[] not null default '{}' check (cardinality(tags) <= 20),
    would_rent_again boolean,
    proof_type       text,
    verification     text not null default 'None' check (verification in ('None', 'Pending', 'Verified', 'Rejected')),
    status           text not null default 'visible' check (status in ('visible', 'hidden')),
    created_at       timestamptz not null default now(),
    updated_at       timestamptz not null default now(),
    unique (property_key, author_id)            -- one review per person per building
);

create table if not exists public.review_reports (
    id          bigint generated always as identity primary key,
    review_id   uuid not null references public.reviews (id) on delete cascade,
    reporter_id uuid not null default auth.uid() references auth.users (id) on delete cascade,
    reason      text not null check (length(reason) between 1 and 200),
    created_at  timestamptz not null default now()
);

create index if not exists reviews_property_key_idx on public.reviews (property_key);

-- Sizes: every sync downloads these, so one account must not be able to make them huge.
alter table public.properties drop constraint if exists properties_key_size;
alter table public.properties add constraint properties_key_size check (length(address_key) <= 400);
alter table public.reviews drop constraint if exists reviews_tags_shape;
alter table public.reviews add constraint reviews_tags_shape check (
    coalesce(array_ndims(tags), 1) = 1 and array_position(tags, null) is null
    and length(array_to_string(tags, '')) <= 600);

-- The key for a building, worked out from its address. It mirrors PropertyStore.AddressKey in the app; both are
-- tested against supabase/tests/address_cases.tsv, so change them together. The app's own key is not trusted:
-- "1 a st", "1 a st." and "1  a st" would otherwise be three buildings, each open to a new review.
create or replace function public.address_key(a text) returns text language plpgsql immutable as $$
declare
    words text[];
    w     text;
    k     text;
    town  text;   -- the second part that says something
    i     int;
    n     int;
begin
    a := btrim(regexp_replace(a, '\s+', ' ', 'g'));   -- the app does the same before working out its key
    words := regexp_split_to_array(btrim(regexp_replace(lower(a), '[^[:alnum:]]+', ' ', 'g')), ' ');
    n := coalesce(array_length(words, 1), 0);
    for i in 1 .. n loop
        w := words[i];
        if i > 1 and w ~ '^[0-9]+(st|nd|rd|th)$' then w := left(w, length(w) - 2); end if;
        w := case
            when w in ('av', 'ave') then 'avenue'
            when w = 'blvd' then 'boulevard'
            when w = 'ct' then 'court'
            when w = 'dr' then 'drive'
            when w = 'ln' then 'lane'
            when w = 'pkwy' then 'parkway'
            when w = 'pl' then 'place'
            when w = 'rd' then 'road'
            when w = 'st' then 'street'
            when w = 'ter' then 'terrace'
            when w = 'n' and i < n and words[i + 1] ~ '^[0-9]' then 'north'
            when w = 's' and i < n and words[i + 1] ~ '^[0-9]' then 'south'
            when w = 'e' and i < n and words[i + 1] ~ '^[0-9]' then 'east'
            when w = 'w' and i < n and words[i + 1] ~ '^[0-9]' then 'west'
            else w
        end;
        words[i] := w;
    end loop;
    k := array_to_string(words, ' ');

    k := regexp_replace(k, ' (usa|united states)$', '');
    -- A ZIP code goes only when a town or borough is there too.
    town := coalesce((array_remove(regexp_split_to_array(a, '\s*,\s*'), ''))[2], '');
    if (town <> ''
            and town !~* '^(n\.?\s?y\.?|n\.?\s?j\.?|new jersey|new york(?=\s*[0-9])|usa)?\s*([0-9]{5}(-[0-9]{4})?)?$')
       or a ~* '\y(bronx|brooklyn|queens|manhattan|staten island)\y,?( ny| new york)?,? [0-9]{5}' then
        if k ~ ' [^ ]+ [^ ]+ [0-9]{5}( [0-9]{4})?$' then
            k := regexp_replace(k, ' [0-9]{5}( [0-9]{4})?$', '');
        end if;
    end if;
    k := regexp_replace(k, ' new jersey$', ' nj');
    k := regexp_replace(k, ' n ([jy])(?= [0-9]{5}|$)', ' n\1', 'g');
    k := regexp_replace(k, ' ny$', '');
    -- "Bronx, New York" and "Yonkers, New York" name the state; "350 5th Ave, New York" means Manhattan.
    if k ~ ' (bronx|brooklyn|queens|manhattan|staten island) new york$' then
        k := regexp_replace(k, ' new york$', '');
    elsif k ~ '[^ ]+ [^ ]+ new york$' then
        k := regexp_replace(k, ' new york$', '')
             || case when position(',' in a) = 0 or btrim(split_part(a, ',', 2)) ~* '^new york' then ' manhattan' else '' end;
    end if;
    return k;
end $$;

-- Keep updated_at current.
create or replace function public.touch_updated_at() returns trigger language plpgsql as $$
begin
    new.updated_at := now();
    return new;
end $$;

drop trigger if exists reviews_touch on public.reviews;
create trigger reviews_touch before update on public.reviews
    for each row execute function public.touch_updated_at();

-- A review stays with its building, so a verified badge can't be carried to another address.
create or replace function public.keep_review_building() returns trigger language plpgsql as $$
begin
    if new.property_key is distinct from old.property_key then
        raise exception 'A review cannot be moved to another building.' using errcode = 'check_violation';
    end if;
    return new;
end $$;

drop trigger if exists reviews_keep_building on public.reviews;
create trigger reviews_keep_building before update on public.reviews
    for each row execute function public.keep_review_building();

-- Review rules: accepted once per version, before posting ------------------------

-- Keep in step with ReviewRules.Version in the app.
create or replace function public.rules_version() returns int language sql immutable as $$ select 1 $$;

create table if not exists public.rule_acceptances (
    user_id     uuid not null default auth.uid() references auth.users (id) on delete cascade,
    version     int  not null check (version >= 1),
    accepted_at timestamptz not null default now(),
    primary key (user_id, version)
);

-- Content filter. The same cases are tested against the app's copy (supabase/tests/content_cases.tsv) -----

-- Slurs and other words to refuse. A moderator fills this in the dashboard; the app can't read it.
create table if not exists public.blocked_terms (term text primary key check (length(term) >= 3));

create or replace function public.content_problem(t text) returns text
language plpgsql stable security definer set search_path = public as $$
begin
    if t is null or t = '' then return null; end if;
    if t ~* '[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}' then return 'email address'; end if;
    if t ~ '(^|[^0-9])(\+?1[ .-]?)?(\([0-9]{3}\)|[0-9]{3})[ .-]?[0-9]{3}[ .-]?[0-9]{4}($|[^0-9])'
       or t ~ '(^|[^0-9-])[0-9]{3}-[0-9]{4}($|[^0-9-])' then return 'phone number'; end if;
    if t ~* '(https?://|www\.)' then return 'link'; end if;
    if t ~* '\m(apt|unit)\.?\s*#?\s*[0-9]{1,4}[a-z]?\M(?!\s*(hours?|days?|weeks?|months?|years?|times?))'
       or t ~* '\mapartment\s*(#\s*[0-9]{1,4}[a-z]?|[0-9]{1,4}[a-z])\M'
       or t ~* '#\s?[0-9]{1,3}[a-z]\M' then return 'apartment number'; end if;
    if t ~* '\m(i[''’]?ll|i will|i[''’]?m going to|i am going to|i[''’]?m gonna|we[''’]?ll|we will)\s+(kill|shoot|stab|hurt|attack|beat up|burn|blow up)\s+(you|him|her|them|the (landlord|super|manager|owner|building|office))\M'
       or t ~* '\mkill yourself\M'
       or t ~* '\m(deserves?|should)\s+(to\s+)?(die|be shot)\M' then return 'threat'; end if;
    if exists (select 1 from blocked_terms b where position(lower(b.term) in lower(t)) > 0) then return 'banned word'; end if;
    return null;
end $$;

create or replace function public.check_review_content() returns trigger
language plpgsql security definer set search_path = public as $$
declare
    problem text;
begin
    if tg_op = 'UPDATE' and new.pros = old.pros and new.cons = old.cons and new.tags = old.tags then
        return new;
    end if;
    problem := public.content_problem(new.pros || E'\n' || new.cons || E'\n' || array_to_string(new.tags, ', '));
    if problem is not null then
        raise exception 'Reviews cannot include a %.', problem using errcode = 'check_violation';
    end if;
    return new;
end $$;

drop trigger if exists reviews_check_content on public.reviews;
create trigger reviews_check_content before insert or update on public.reviews
    for each row execute function public.check_review_content();

create or replace function public.check_property_content() returns trigger
language plpgsql security definer set search_path = public as $$
declare
    -- so extra spaces, or a full stop after "4B" or "Rear", can't hide a unit
    plain text := regexp_replace(regexp_replace(new.address, ' {2,}', ' ', 'g'),
        '([0-9]{1,3}-?[a-z]|rear|front|basement|bsmt|penthouse|floor|fl|upstairs|downstairs)\.+(?=\s*(,|$)|\s+(bronx|brooklyn|queens|manhattan|staten island|new york|new jersey|nj|ny)\y)', '\1', 'gi');
    roadless text;                                                  -- "Route 9W" is a road, not an apartment
    unnumbered text;                               -- likewise "Route 4 B" and "County Road No. 5"
    span text[];
    checked text;                                 -- the address as the content filter reads it
    ends constant text := '(?=\s*(,|$)|\s+(bronx|brooklyn|queens|manhattan|staten island|new york|new jersey|nj|ny)\y)';
begin
    roadless := regexp_replace(plain, '\y(route|rte|rt|highway|hwy|u\.?s|cr)\y\.?\s*[0-9]{1,3}-?[a-z]\y', 'road', 'gi');
    unnumbered := regexp_replace(plain,
        '\y(route|rte|rt|highway|hwy|u\.?s|cr|county road|county rd)\y\.?\s*(no\.?\s*)?[0-9]{1,4}(\s[a-z]\y)?', 'route', 'gi');
    -- An apartment or floor next to a review points at the person who wrote it. The app takes these off.
    if tg_op = 'INSERT' or new.address is distinct from old.address then
        -- Plain letters, digits and address punctuation only: look-alike characters would get their own key
        -- here while the app shows one building, so one account could review it over and over.
        if plain !~ '^[A-Za-z0-9 .,''/&:À-ÖØ-öø-ÿ-]+$'
           or plain !~ '^\s*[0-9]'
           -- The same shapes the app takes off (NycPublicRecords.UnitParts; cases in tests/unit_cases.tsv).
           or plain ~* '[,\s/.-](apartment|apt|unit|unt|suite|ste)(?![a-z])\.?\s*(no\.?\s*)?#?\s*([a-z-]*[0-9]|[a-z]{1,3}($|[^a-z0-9_À-ÖØ-öø-ÿ-])|front|rear|basement|bsmt|penthouse|ground|upper|lower|left|right|garden|top|attic|cellar)'
           or plain ~ ',[^,A-Za-z0-9À-ÖØ-öø-ÿ]*(,|$)' or plain ~ '[/-]\s*$'   -- parts that say nothing
           or plain ~* '[,\s/-]([0-9]{1,2}(st|nd|rd|th)|top|ground|first|second|third|fourth|fifth|sixth|upper|lower|garden)\s+(floor|flr|fl)\y'
           or plain ~* '[,\s/-](ph\s?[0-9]{1,2}[a-z]?|flat\s?[0-9]{1,3}[a-z]?|upstairs|downstairs)\y'
           or plain ~* '[,\s](floor|flr|fl|room|rm)\y\.?\s*(no\.?\s*)?[0-9]{1,4}[a-z]?\y'
           or roadless ~* '^\s*\S+\s+(.*[\s,/.-])?[0-9]{1,3}-?[a-z](?=\s*(,|$)|\s+(bronx|brooklyn|queens|manhattan|staten island|new york|new jersey|nj|ny)\y|\s+[0-9]{5}\y)'
           or plain ~* ',\s*([0-9]{1,4}([ -]?[a-z]|[a-z]{2})?|[a-z][ -]?[0-9]{1,3}|no\.?\s*[0-9]{1,4}[a-z]?|(rear|front|basement|bsmt|penthouse|ph)(\s+(apartment|apt|unit|suite|floor))?)(?=\s*(,|$)|\s+(bronx|brooklyn|queens|manhattan|staten island|new york|new jersey|nj|ny)\y)'
           or plain ~* '\y(st|street|ave|av|avenue|road|rd|blvd|boulevard|place|pl|drive|dr|lane|ln|court|ct|terrace|ter|parkway|pkwy)\y\.?\s+([0-9]{1,3}(-?[a-z]|\s[a-df-mo-rt-vx-z])|(rear|front|basement|bsmt|penthouse|ph)(\s+(apartment|apt|unit|suite|floor))?)(?=\s*(,|$)|\s+(bronx|brooklyn|queens|manhattan|staten island|new york|new jersey|nj|ny)\y)'
           or plain ~* '\s*[/-]\s*(rear|front|basement|bsmt|penthouse|ph)(\s+(apartment|apt|unit|suite|floor))?(?=\s*(,|$)|\s+(bronx|brooklyn|queens|manhattan|staten island|new york|new jersey|nj|ny)\y)'
           or plain ~* ('[,\s/-][0-9]{1,2}\s?fl\y\.?' || ends)
           or plain ~* ('^\s*\S+\s+.*\S\s+(rear|basement|bsmt|penthouse|ph)(\s+(apartment|apt|unit|suite|floor))?' || ends)
           or unnumbered ~* ('^\s*\S+\s+.*[a-z''.]\s+[0-9]{1,3}\s[a-df-mo-rt-vx-z]' || ends)
           or unnumbered ~* ('\y(st|street|ave|av|avenue|road|rd|blvd|boulevard|place|pl|drive|dr|lane|ln|court|ct|terrace|ter|parkway|pkwy)\y\.?\s+no\.?\s*[0-9]{1,4}[a-z]?' || ends) then
            raise exception 'Give the building''s street address, without an apartment or floor.' using errcode = 'check_violation';
        end if;
    end if;
    -- "998-1000 Broadway" is a range of house numbers, not a phone number.
    span := regexp_match(new.address, '^\s*([0-9]{1,4})-([0-9]{1,4})\s+[^0-9\s]');
    checked := new.address;
    if span is not null and span[2]::int - span[1]::int between 0 and 200 then
        checked := regexp_replace(new.address, '^\s*[0-9]{1,4}-[0-9]{1,4}', '1');
    end if;
    if public.content_problem(checked || E'\n' || new.landlord) is not null then
        raise exception 'That building name or address is not allowed.' using errcode = 'check_violation';
    end if;
    return new;
end $$;

drop trigger if exists properties_check_content on public.properties;
create trigger properties_check_content before insert or update of address, landlord on public.properties
    for each row execute function public.check_property_content();

alter table public.reviews drop constraint if exists reviews_known_values;
alter table public.reviews add constraint reviews_known_values check (
    tenancy_status in ('Current tenant', 'Former tenant', 'Unspecified')
    and (proof_type is null or length(proof_type) <= 40));

-- Publishing delay: reviews uploaded together must not appear together ------------

alter table public.reviews add column if not exists publish_at timestamptz not null default now();

-- Runs for new reviews only in effect: an edit's upsert does not copy publish_at onto the stored row.
create or replace function public.set_publish_time() returns trigger language plpgsql as $$
begin
    new.publish_at := now() + interval '2 hours' + random() * interval '46 hours';
    return new;
end $$;

drop trigger if exists reviews_publish_time on public.reviews;
create trigger reviews_publish_time before insert on public.reviews
    for each row execute function public.set_publish_time();

-- A new account can't flood the app. Posts are counted apart from the reviews, so deleting one doesn't
-- give the attempt back. Only the last day is kept.
create table if not exists public.post_log (
    author_id uuid not null references auth.users (id) on delete cascade,
    at        timestamptz not null default now()
);
create index if not exists post_log_author_idx on public.post_log (author_id);

create or replace function public.limit_new_reviews() returns trigger
language plpgsql security definer set search_path = public as $$
begin
    if auth.uid() is not null and not exists (select 1 from public.reviews where id = new.id) then
        -- One at a time per account, so requests sent together can't all slip under the limit.
        perform pg_advisory_xact_lock(hashtextextended(auth.uid()::text, 0));
        delete from post_log where at <= now() - interval '1 day';
        if (select count(*) from post_log where author_id = auth.uid()) >= 5 then
            raise exception 'You can post up to 5 reviews a day.' using errcode = 'check_violation';
        end if;
        insert into post_log (author_id) values (auth.uid());
    end if;
    return new;
end $$;

drop trigger if exists reviews_limit on public.reviews;
create trigger reviews_limit before insert on public.reviews
    for each row execute function public.limit_new_reviews();

-- A verified badge covers the text that was checked, so an edit by the author removes it.
create or replace function public.reset_verification_on_edit() returns trigger language plpgsql as $$
begin
    if auth.uid() = old.author_id
       and row(new.maintenance, new.communication, new.habitability, new.lease_fairness, new.pros, new.cons, new.tags)
           is distinct from
           row(old.maintenance, old.communication, old.habitability, old.lease_fairness, old.pros, old.cons, old.tags) then
        new.verification := 'None';
    end if;
    return new;
end $$;

drop trigger if exists reviews_reset_verification on public.reviews;
create trigger reviews_reset_verification before update on public.reviews
    for each row execute function public.reset_verification_on_edit();

-- Deleting a removed review must not clear the way to post it again ---------------

create table if not exists public.removed_reviews (
    property_key text not null,
    author_id    uuid not null references auth.users (id) on delete cascade,
    primary key (property_key, author_id)
);
alter table public.removed_reviews add column if not exists review_id uuid;

create or replace function public.remember_removal() returns trigger
language plpgsql security definer set search_path = public as $$
begin
    -- When the whole account is being deleted the user row is already gone, and nothing is kept.
    if old.status = 'hidden' and exists (select 1 from auth.users where id = old.author_id) then
        insert into removed_reviews (property_key, author_id, review_id)
            values (old.property_key, old.author_id, old.id)
            on conflict (property_key, author_id) do update set review_id = excluded.review_id;
    end if;
    return null;
end $$;

drop trigger if exists reviews_remember_removal on public.reviews;
create trigger reviews_remember_removal after delete on public.reviews
    for each row execute function public.remember_removal();

-- A deleted review's id is never used again: the moderation log and readers' blocks still point at it.
create table if not exists public.deleted_review_ids (id uuid primary key);

create or replace function public.retire_review_id() returns trigger
language plpgsql security definer set search_path = public as $$
begin
    insert into deleted_review_ids (id) values (old.id) on conflict do nothing;
    return null;
end $$;

drop trigger if exists reviews_retire_id on public.reviews;
create trigger reviews_retire_id after delete on public.reviews
    for each row execute function public.retire_review_id();

-- New words are a new review as far as reports, disputes and replies go.
alter table public.reviews add column if not exists revision int not null default 1;

create or replace function public.count_revision() returns trigger language plpgsql as $$
begin
    if row(new.pros, new.cons, new.tags) is distinct from row(old.pros, old.cons, old.tags) then
        new.revision := old.revision + 1;
    end if;
    return new;
end $$;

drop trigger if exists reviews_count_revision on public.reviews;
create trigger reviews_count_revision before update on public.reviews
    for each row execute function public.count_revision();

-- Saving a review -----------------------------------------------------------------

-- The only way the app writes a review. It adds the building if needed and says nothing about whether it was
-- already there: that would tell a landlord that an unpublished review exists.
create or replace function public.save_review(p_address text, p_landlord text, p_review jsonb) returns void
language plpgsql security definer set search_path = public as $$
declare
    r        public.reviews;
    existing public.reviews;
    building text;
begin
    if auth.uid() is null or not exists (select 1 from rule_acceptances
                                         where user_id = auth.uid() and version >= rules_version()) then
        raise exception 'Accept the review rules before posting.' using errcode = 'insufficient_privilege';
    end if;
    perform public.require_not_blocked();
    r := jsonb_populate_record(null::public.reviews, p_review);
    select * into existing from reviews where id = r.id;

    if existing.id is not null then
        -- The building never changes on an edit, whatever the app sends.
        if existing.author_id <> auth.uid() then
            raise exception 'That review cannot be saved.' using errcode = 'insufficient_privilege';
        end if;
        update reviews set
            maintenance = r.maintenance, communication = r.communication, habitability = r.habitability,
            lease_fairness = r.lease_fairness, pros = coalesce(r.pros, ''), cons = coalesce(r.cons, ''),
            tenancy_status = coalesce(r.tenancy_status, 'Unspecified'), tags = coalesce(r.tags, '{}'),
            would_rent_again = r.would_rent_again, proof_type = r.proof_type
        where id = r.id;
        return;
    end if;

    if exists (select 1 from deleted_review_ids where id = r.id) then
        raise exception 'That review cannot be saved.' using errcode = 'insufficient_privilege';
    end if;
    building := public.address_key(p_address);
    r.property_key := building;
    if exists (select 1 from removed_reviews where author_id = auth.uid() and property_key = building) then
        raise exception 'A moderator removed your review of this building, so a new one can''t be posted.'
            using errcode = 'insufficient_privilege';
    end if;
    -- The first review names the building. The name is taken again only if every review of it is gone;
    -- otherwise a second account could rename it, so fixing a name is for moderators (set_landlord).
    insert into properties as p (address_key, address, landlord) values (building, p_address, p_landlord)
        on conflict (address_key) do update set
            address  = case when exists (select 1 from reviews x where x.property_key = p.address_key)
                            then p.address else excluded.address end,
            landlord = excluded.landlord
        where not exists (select 1 from reviews x where x.property_key = p.address_key);
    insert into reviews (id, property_key, maintenance, communication, habitability, lease_fairness, pros, cons,
                         tenancy_status, tags, would_rent_again, proof_type)
    values (r.id, r.property_key, r.maintenance, r.communication, r.habitability, r.lease_fairness,
            coalesce(r.pros, ''), coalesce(r.cons, ''), coalesce(r.tenancy_status, 'Unspecified'),
            coalesce(r.tags, '{}'), r.would_rent_again, r.proof_type);
end $$;

-- Moderation, disputes and company replies ---------------------------------------

create table if not exists public.moderators (
    user_id uuid primary key references auth.users (id) on delete cascade
);

-- Kept even if the review is later deleted, and never holds who wrote it.
create table if not exists public.moderation_log (
    id        bigint generated always as identity primary key,
    at        timestamptz not null default now(),
    moderator uuid,                      -- null: done in the database dashboard
    review_id uuid not null,
    action    text not null,
    reason    text not null default ''
);

create table if not exists public.disputes (
    id            bigint generated always as identity primary key,
    review_id     uuid not null references public.reviews (id) on delete cascade,
    filed_by      uuid default auth.uid() references auth.users (id) on delete set null,
    role          text not null check (role in ('renter', 'owner_or_manager', 'other')),
    reason        text not null check (length(reason) between 10 and 2000),
    status        text not null default 'received'
                  check (status in ('received', 'removed', 'kept', 'appealed', 'appeal_removed', 'appeal_kept')),
    decision_note text not null default '',
    -- Each side may appeal once. Only moderators can read the words: they can say who the writer is.
    filer_appeal  text check (length(filer_appeal) <= 2000),
    author_appeal text check (length(author_appeal) <= 2000),
    filer_appealed boolean generated always as (filer_appeal is not null) stored,
    hid_review    boolean not null default false,   -- this dispute took the review down
    created_at    timestamptz not null default now(),
    decided_at    timestamptz,
    unique (review_id, filed_by)
);

alter table public.review_reports add column if not exists resolved_at timestamptz;

-- One report and one dispute per person for each version of the text.
alter table public.review_reports add column if not exists revision int not null default 1;
alter table public.disputes add column if not exists revision int not null default 1;
alter table public.review_reports drop constraint if exists review_reports_review_id_reporter_id_key;
alter table public.disputes drop constraint if exists disputes_review_id_filed_by_key;
create unique index if not exists review_reports_once on public.review_reports (review_id, reporter_id, revision);
create unique index if not exists disputes_once on public.disputes (review_id, filed_by, revision);

-- Stamps the version being complained about, and stops one account flooding the moderators.
create or replace function public.stamp_complaint() returns trigger
language plpgsql security definer set search_path = public as $$
declare
    recent int;
begin
    new.revision := coalesce((select revision from reviews where id = new.review_id), 1);
    if auth.uid() is not null then
        perform public.require_not_blocked();
        perform pg_advisory_xact_lock(hashtextextended(auth.uid()::text, 0));
        if tg_table_name = 'disputes' then
            select count(*) into recent from disputes where filed_by = auth.uid() and created_at > now() - interval '1 day';
            if recent >= 5 then raise exception 'You can send up to 5 disputes a day.' using errcode = 'check_violation'; end if;
        else
            select count(*) into recent from review_reports where reporter_id = auth.uid() and created_at > now() - interval '1 day';
            if recent >= 20 then raise exception 'You can send up to 20 reports a day.' using errcode = 'check_violation'; end if;
        end if;
    end if;
    return new;
end $$;

drop trigger if exists disputes_stamp on public.disputes;
create trigger disputes_stamp before insert on public.disputes
    for each row execute function public.stamp_complaint();
drop trigger if exists review_reports_stamp on public.review_reports;
create trigger review_reports_stamp before insert on public.review_reports
    for each row execute function public.stamp_complaint();

create table if not exists public.review_replies (
    review_id uuid primary key references public.reviews (id) on delete cascade,
    body      text not null check (length(body) between 1 and 2000),
    posted_at timestamptz not null default now()
);

-- A reply answers particular words. If the writer changes them, readers are told.
alter table public.review_replies add column if not exists before_edit boolean not null default false;

create or replace function public.mark_reply_before_edit() returns trigger
language plpgsql security definer set search_path = public as $$
begin
    if new.revision <> old.revision then
        update review_replies set before_edit = true where review_id = new.id;
    end if;
    return null;
end $$;

drop trigger if exists reviews_mark_reply on public.reviews;
create trigger reviews_mark_reply after update on public.reviews
    for each row execute function public.mark_reply_before_edit();

create or replace function public.require_moderator() returns void
language plpgsql security definer set search_path = public as $$
begin
    -- No user id means the database dashboard or the service_role key; the app always has one.
    if auth.uid() is not null and not exists (select 1 from moderators where user_id = auth.uid()) then
        raise exception 'Moderators only.' using errcode = 'insufficient_privilege';
    end if;
end $$;

-- So the app knows whether to show the moderator screen. The actions check again for themselves.
create or replace function public.is_moderator() returns boolean
language sql stable security definer set search_path = public as $$
    select exists (select 1 from moderators where user_id = auth.uid())
$$;

-- Every change of status or badge is logged, however it was made.
create or replace function public.log_moderation() returns trigger
language plpgsql security definer set search_path = public as $$
begin
    if new.status is distinct from old.status then
        insert into moderation_log (moderator, review_id, action, reason)
        values (auth.uid(), new.id, case new.status when 'hidden' then 'hide' else 'restore' end,
                coalesce(current_setting('app.reason', true), ''));
    end if;
    if new.verification is distinct from old.verification and new.verification in ('Verified', 'Rejected') then
        insert into moderation_log (moderator, review_id, action, reason)
        values (auth.uid(), new.id, case new.verification when 'Verified' then 'verify' else 'reject' end,
                coalesce(current_setting('app.reason', true), ''));
    end if;
    return null;
end $$;

drop trigger if exists reviews_log_moderation on public.reviews;
create trigger reviews_log_moderation after update on public.reviews
    for each row execute function public.log_moderation();

-- 'restore' on a visible review means "keep": it closes the reports.
create or replace function public.moderate_review(p_review uuid, p_action text, p_reason text) returns void
language plpgsql security definer set search_path = public as $$
declare
    was text;
begin
    perform require_moderator();
    if p_action not in ('hide', 'restore', 'verify', 'reject') or coalesce(trim(p_reason), '') = '' then
        raise exception 'Give an action (hide, restore, verify, reject) and a reason.' using errcode = 'check_violation';
    end if;
    select status into was from reviews where id = p_review for update;
    if was is null then raise exception 'No such review.' using errcode = 'no_data_found'; end if;
    -- A removal with a dispute waiting must go through decide_dispute, or the writer gets no notice or appeal.
    if p_action = 'hide' and was = 'visible' and coalesce(current_setting('app.deciding', true), '') <> 'yes'
       and exists (select 1 from disputes where review_id = p_review and status in ('received', 'appealed')) then
        raise exception 'Decide the open dispute on this review instead.' using errcode = 'check_violation';
    end if;
    perform set_config('app.reason', p_reason, true);
    update reviews set
        status       = case p_action when 'hide' then 'hidden' when 'restore' then 'visible' else status end,
        verification = case p_action when 'verify' then 'Verified' when 'reject' then 'Rejected' else verification end
    where id = p_review;
    if p_action in ('hide', 'restore') then
        update review_reports set resolved_at = now() where review_id = p_review and resolved_at is null;
        update disputes set hid_review = false where review_id = p_review;
        if p_action = 'restore' then
            delete from removed_reviews x using reviews r
            where r.id = p_review and x.author_id = r.author_id and x.property_key = r.property_key;
        end if;
        if (p_action = 'restore' and was = 'visible') or (p_action = 'hide' and was = 'hidden') then
            insert into moderation_log (moderator, review_id, action, reason)
            values (auth.uid(), p_review, case p_action when 'hide' then 'stay_hidden' else 'keep' end, p_reason);
        end if;
    end if;
end $$;

-- What needs a moderator, oldest first. No author ids.
drop function if exists public.moderation_queue();
create function public.moderation_queue()
returns table (review_id uuid, property_key text, pros text, cons text, status text,
               reports bigint, report_reasons text[], open_dispute bigint, dispute_reason text,
               filer_appeal text, author_appeal text)
language plpgsql security definer set search_path = public as $$
begin
    perform require_moderator();
    return query
        select r.id, r.property_key, r.pros, r.cons, r.status,
               (select count(*) from review_reports x where x.review_id = r.id and x.resolved_at is null),
               (select array_agg(distinct x.reason) from review_reports x
                where x.review_id = r.id and x.resolved_at is null),
               d.id, d.reason, d.filer_appeal, d.author_appeal
        from reviews r
        left join lateral (select * from disputes x
                           where x.review_id = r.id and x.status in ('received', 'appealed')
                           order by x.created_at limit 1) d on true
        where d.id is not null
           or exists (select 1 from review_reports x where x.review_id = r.id and x.resolved_at is null)
        order by coalesce(d.created_at, (select min(x.created_at) from review_reports x
                                         where x.review_id = r.id and x.resolved_at is null));
end $$;

-- Removed reviews, newest first, so a removal can be undone. One its writer has since deleted can't come back,
-- but stays listed so the writer can still be stopped.
drop function if exists public.removed_by_moderators();   -- its columns have changed
create or replace function public.removed_by_moderators()
returns table (review_id uuid, property_key text, pros text, cons text, reason text, deleted boolean)
language plpgsql security definer set search_path = public as $$
begin
    perform require_moderator();
    return query
        (select r.id, r.property_key, r.pros, r.cons,
                coalesce((select l.reason from moderation_log l
                          where l.review_id = r.id and l.action = 'hide' order by l.id desc limit 1), ''),
                false
         from reviews r
         where r.status = 'hidden'
         order by r.updated_at desc
         limit 50)
        union all
        (select x.review_id, x.property_key, ''::text, ''::text, l.reason, true
         from removed_reviews x
         cross join lateral (select m.id, m.reason from moderation_log m
                             where m.review_id = x.review_id and m.action = 'hide' order by m.id desc limit 1) l
         where not exists (select 1 from reviews r where r.id = x.review_id)
         order by l.id desc
         limit 50);
end $$;

create or replace function public.post_reply(p_review uuid, p_body text, p_reason text) returns void
language plpgsql security definer set search_path = public as $$
begin
    perform require_moderator();
    if content_problem(p_body) is not null or coalesce(trim(p_reason), '') = '' then
        raise exception 'The reply breaks the rules, or no reason was given.' using errcode = 'check_violation';
    end if;
    insert into review_replies (review_id, body) values (p_review, trim(p_body))
        on conflict (review_id) do update set body = excluded.body, posted_at = now(), before_edit = false;
    insert into moderation_log (moderator, review_id, action, reason) values (auth.uid(), p_review, 'reply', p_reason);
end $$;

-- The first review of a building names its company. This puts a wrong name right.
create or replace function public.set_landlord(p_review uuid, p_landlord text, p_reason text) returns void
language plpgsql security definer set search_path = public as $$
declare
    building text;
    was      text;
begin
    perform require_moderator();
    if coalesce(trim(p_landlord), '') = '' or coalesce(trim(p_reason), '') = '' then
        raise exception 'Give the company name and a reason.' using errcode = 'check_violation';
    end if;
    select property_key into building from reviews where id = p_review;
    select landlord into was from properties where address_key = building for update;
    if was is null then raise exception 'No such review.' using errcode = 'no_data_found'; end if;
    update properties set landlord = trim(p_landlord) where address_key = building;
    insert into moderation_log (moderator, review_id, action, reason)
    values (auth.uid(), p_review, 'set_landlord', p_reason || ' (was: ' || was || ')');
end $$;

-- Stopping an abusive account (App Store guideline 1.2 asks for this). Moderators act on a review and never
-- learn who wrote it. What it already posted stays unless removed one by one: taking it all down at once
-- would show the world which reviews share a writer.
create table if not exists public.blocked_authors (
    user_id    uuid primary key references auth.users (id) on delete cascade,
    blocked_at timestamptz not null default now()
);
alter table public.blocked_authors enable row level security;
revoke all on public.blocked_authors from public, anon, authenticated;

create or replace function public.set_author_block(p_review uuid, p_block boolean, p_reason text) returns void
language plpgsql security definer set search_path = public as $$
declare
    who uuid;
begin
    perform require_moderator();
    if p_block is null or coalesce(trim(p_reason), '') = '' then
        raise exception 'Give a reason.' using errcode = 'check_violation';
    end if;
    select author_id into who from reviews where id = p_review;
    if who is null then   -- removed, then deleted by its writer
        select author_id into who from removed_reviews where review_id = p_review limit 1;
    end if;
    if who is null then raise exception 'No such review.' using errcode = 'no_data_found'; end if;
    if p_block then
        insert into blocked_authors (user_id) values (who) on conflict do nothing;
    else
        delete from blocked_authors where user_id = who;
    end if;
    insert into moderation_log (moderator, review_id, action, reason)
    values (auth.uid(), p_review, case when p_block then 'block_writer' else 'unblock_writer' end, p_reason);
end $$;
revoke all on function public.set_author_block(uuid, boolean, text) from public, anon;
grant execute on function public.set_author_block(uuid, boolean, text) to authenticated;

create or replace function public.require_not_blocked() returns void
language plpgsql security definer set search_path = public as $$
begin
    if exists (select 1 from blocked_authors where user_id = auth.uid()) then
        raise exception 'Posting is turned off for this account. Email buildingrater.support@gmail.com if you think that is a mistake.'
            using errcode = 'insufficient_privilege';
    end if;
end $$;
revoke all on function public.require_not_blocked() from public, anon, authenticated;

create or replace function public.decide_dispute(p_dispute bigint, p_remove boolean, p_note text) returns void
language plpgsql security definer set search_path = public as $$
declare
    d       disputes;
    current text;
begin
    perform require_moderator();
    select * into d from disputes where id = p_dispute for update;
    if d.id is null or d.status not in ('received', 'appealed') then
        raise exception 'No open dispute with that number.' using errcode = 'check_violation';
    end if;
    if coalesce(trim(p_note), '') = '' then
        raise exception 'Write the reason for the decision.' using errcode = 'check_violation';
    end if;
    select status into current from reviews where id = d.review_id;

    -- Only undo what a dispute did: "keep" never restores a review hidden for another reason.
    if p_remove and current = 'visible' then
        perform set_config('app.deciding', 'yes', true);
        perform moderate_review(d.review_id, 'hide', p_note);
        perform set_config('app.deciding', '', true);
        update disputes set hid_review = true where id = p_dispute;
    elsif not p_remove
          and exists (select 1 from disputes x where x.review_id = d.review_id and x.hid_review)
          and not exists (select 1 from disputes x where x.review_id = d.review_id and x.id <> d.id
                          and (x.status in ('removed', 'appeal_removed') or (x.status = 'appealed' and x.hid_review))) then
        perform moderate_review(d.review_id, 'restore', p_note);
    end if;

    update disputes set
        status = case when d.status = 'appealed' then 'appeal_' else '' end || case when p_remove then 'removed' else 'kept' end,
        decision_note = p_note,
        decided_at = now()
    where id = p_dispute;
    insert into moderation_log (moderator, review_id, action, reason)
    values (auth.uid(), d.review_id, case when p_remove then 'dispute_remove' else 'dispute_keep' end, p_note);
end $$;

-- Whoever lost may appeal, once each: the filer while the review is up, its author while it is down.
create or replace function public.appeal_dispute(p_dispute bigint, p_text text) returns void
language plpgsql security definer set search_path = public as $$
declare
    d      disputes;
    author uuid;
    filer  boolean;
begin
    select * into d from disputes where id = p_dispute for update;
    select author_id into author from reviews where id = d.review_id;
    filer := d.status in ('kept', 'appeal_kept') and d.filed_by = auth.uid() and d.filer_appeal is null;
    if auth.uid() is null or d.id is null or not (coalesce(filer, false)
        or coalesce(d.status in ('removed', 'appeal_removed') and author = auth.uid() and d.author_appeal is null, false)) then
        raise exception 'There is nothing here for you to appeal.' using errcode = 'insufficient_privilege';
    end if;
    if length(coalesce(trim(p_text), '')) < 10 then
        raise exception 'Explain your appeal in a sentence or two.' using errcode = 'check_violation';
    end if;
    update disputes set status = 'appealed',
        filer_appeal  = case when filer then left(trim(p_text), 2000) else filer_appeal end,
        author_appeal = case when filer then author_appeal else left(trim(p_text), 2000) end
    where id = p_dispute;
end $$;

-- Decisions on disputes about your own reviews. It never says who filed them or why.
drop function if exists public.my_review_notices();
create function public.my_review_notices()
returns table (dispute_id bigint, review_id uuid, status text, note text, can_appeal boolean)
language sql stable security definer set search_path = public as $$
    select d.id, d.review_id, d.status, d.decision_note,
           d.status in ('removed', 'appeal_removed') and d.author_appeal is null
    from disputes d join reviews r on r.id = d.review_id
    where r.author_id = auth.uid() and d.status <> 'received'
$$;

create or replace function public.is_published(p_review uuid) returns boolean
language sql stable security definer set search_path = public as $$
    select exists (select 1 from reviews where id = p_review and status = 'visible' and publish_at <= now())
$$;

-- Removes the account and, through the foreign keys, its reviews, reports and acceptances.
create or replace function public.delete_my_account() returns void
language plpgsql security definer set search_path = public as $$
begin
    if auth.uid() is null then
        raise exception 'Not signed in.' using errcode = 'insufficient_privilege';
    end if;
    delete from auth.users where id = auth.uid();
end $$;

-- Row-level security ---------------------------------------------------------

alter table public.rule_acceptances enable row level security;
alter table public.blocked_terms    enable row level security;
alter table public.moderators       enable row level security;
alter table public.moderation_log   enable row level security;
alter table public.disputes         enable row level security;
alter table public.review_replies   enable row level security;
alter table public.removed_reviews  enable row level security;
alter table public.post_log         enable row level security;
alter table public.deleted_review_ids enable row level security;

drop policy if exists "accept rules" on public.rule_acceptances;
create policy "accept rules" on public.rule_acceptances
    for insert to authenticated with check (user_id = auth.uid() and version <= public.rules_version());
drop policy if exists "read own acceptance" on public.rule_acceptances;
create policy "read own acceptance" on public.rule_acceptances
    for select to authenticated using (user_id = auth.uid());

drop policy if exists "file disputes" on public.disputes;
create policy "file disputes" on public.disputes
    for insert to authenticated with check (filed_by = auth.uid() and public.is_published(review_id));
drop policy if exists "read own disputes" on public.disputes;
create policy "read own disputes" on public.disputes
    for select to authenticated using (filed_by = auth.uid());

alter table public.properties     enable row level security;
alter table public.reviews        enable row level security;
alter table public.review_reports enable row level security;

-- The app has no access to the properties table: it adds buildings through save_review and reads them through
-- public_properties.
drop policy if exists "read properties" on public.properties;
drop policy if exists "add properties" on public.properties;

drop policy if exists "read visible or own reviews" on public.reviews;
drop policy if exists "read own reviews" on public.reviews;
create policy "read own reviews" on public.reviews
    for select to authenticated using (author_id = auth.uid());

-- No insert or update: see save_review.
drop policy if exists "write own reviews" on public.reviews;
drop policy if exists "edit own reviews" on public.reviews;

drop policy if exists "delete own reviews" on public.reviews;
create policy "delete own reviews" on public.reviews
    for delete to authenticated using (author_id = auth.uid());

drop policy if exists "file reports" on public.review_reports;
create policy "file reports" on public.review_reports
    for insert to authenticated with check (reporter_id = auth.uid() and public.is_published(review_id));
-- No select policy on review_reports: only the dashboard / service_role can read them.

-- Column privileges: the app can't set verification, status or dates itself ------

revoke all on public.properties, public.reviews, public.review_reports, public.rule_acceptances,
    public.blocked_terms, public.moderators, public.moderation_log, public.disputes, public.review_replies,
    public.removed_reviews, public.post_log, public.deleted_review_ids
    from anon, authenticated;

grant select (user_id, version), insert (version) on public.rule_acceptances to authenticated;
grant select (id, review_id, role, reason, status, decision_note, filer_appealed, created_at),
      insert (review_id, role, reason) on public.disputes to authenticated;

-- Supabase lets every role call new functions unless told otherwise.
revoke all on function public.require_moderator(), public.moderate_review(uuid, text, text), public.moderation_queue(),
    public.post_reply(uuid, text, text), public.decide_dispute(bigint, boolean, text),
    public.appeal_dispute(bigint, text), public.my_review_notices(), public.delete_my_account(),
    public.content_problem(text), public.is_published(uuid), public.save_review(text, text, jsonb), public.is_moderator(),
    public.removed_by_moderators(), public.set_landlord(uuid, text, text), public.address_key(text)
    from public, anon, authenticated;
grant execute on function public.moderate_review(uuid, text, text), public.moderation_queue(),
    public.post_reply(uuid, text, text), public.decide_dispute(bigint, boolean, text),
    public.appeal_dispute(bigint, text), public.my_review_notices(), public.delete_my_account(),
    public.is_published(uuid), public.save_review(text, text, jsonb), public.is_moderator(),
    public.removed_by_moderators(), public.set_landlord(uuid, text, text)
    to authenticated;

-- The app reads everyone's reviews through public_reviews below. It may delete its own.
grant select (id, property_key, maintenance, communication, habitability, lease_fairness,
              pros, cons, tenancy_status, tags, would_rent_again, proof_type), delete
    on public.reviews to authenticated;

grant insert (review_id, reason) on public.review_reports to authenticated;

-- What the app may read about reviews. It leaves out author_id (the same id on several buildings would link a
-- renter's reviews together and could unmask them) and rounds the date to the month. Others see a review only
-- after its publishing delay; its author sees it straight away.
-- The views run with their owner's rights, so they repeat the visibility rules themselves.
create or replace view public.public_reviews with (security_barrier = true) as
    select r.id, r.property_key, r.maintenance, r.communication, r.habitability, r.lease_fairness, r.pros, r.cons,
           r.tenancy_status, r.tags, r.would_rent_again, r.verification,
           case when r.author_id = auth.uid() then r.proof_type end as proof_type,
           date_trunc('month', r.created_at at time zone 'utc')::date as created_month,
           coalesce(r.author_id = auth.uid(), false) as is_mine,
           coalesce(r.author_id = auth.uid() and r.status = 'visible' and r.publish_at > now(), false) as is_waiting,
           coalesce(r.author_id = auth.uid() and r.status = 'hidden', false) as is_hidden,
           case when p.before_edit then 'Written before this review was edited: ' else '' end || p.body as reply
    from public.reviews r
    left join public.review_replies p on p.review_id = r.id
    where (r.status = 'visible' and r.publish_at <= now()) or r.author_id = auth.uid()
    order by r.id;   -- ids are random; insertion order would put one renter's reviews side by side

create or replace view public.public_properties with (security_barrier = true) as
    select b.address_key, b.address, b.landlord
    from public.properties b
    where exists (select 1 from public.reviews r
                  where r.property_key = b.address_key and r.status = 'visible' and r.publish_at <= now())
    order by b.address_key;

revoke all on public.public_reviews, public.public_properties from public, anon, authenticated;
grant select on public.public_reviews, public.public_properties to authenticated;

-- Moderation (database dashboard or a moderator account):
--   select * from moderation_queue();
--   select moderate_review('<review id>', 'hide', 'why');        -- or restore, verify, reject
--   select decide_dispute(<number>, true, 'why');                -- true removes the review
--   select post_reply('<review id>', 'the company''s words', 'how you checked who sent it');
--   select set_landlord('<review id>', 'Right Company LLC', 'how you know');
-- Make yourself a moderator from the app: insert into moderators values ('<your user id>');

-- Buildings saved before the server worked out keys move to the new key, so their one-review-per-person
-- limit and any moderator removal still apply. A review that would collide with another by the same
-- person stays where it is. Safe to run again.
do $$
declare
    p record;
    k text;
begin
    alter table public.properties disable trigger user;
    alter table public.reviews disable trigger user;
    for p in select * from public.properties where address_key <> public.address_key(address) loop
        k := public.address_key(p.address);
        continue when k = '';
        insert into public.properties (address_key, address, landlord, created_by, created_at)
            values (k, p.address, p.landlord, p.created_by, p.created_at)
            on conflict do nothing;
        update public.reviews r set property_key = k
            where r.property_key = p.address_key
              and not exists (select 1 from public.reviews x where x.property_key = k and x.author_id = r.author_id);
        insert into public.removed_reviews (property_key, author_id)
            select k, author_id from public.removed_reviews where property_key = p.address_key
            on conflict do nothing;
        delete from public.properties
            where address_key = p.address_key
              and not exists (select 1 from public.reviews where property_key = p.address_key);
    end loop;
    alter table public.properties enable trigger user;
    alter table public.reviews enable trigger user;
end $$;
