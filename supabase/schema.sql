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
    created_at  timestamptz not null default now(),
    unique (review_id, reporter_id)
);

create index if not exists reviews_property_key_idx on public.reviews (property_key);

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

create or replace function public.check_review_content() returns trigger language plpgsql as $$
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

create or replace function public.check_property_content() returns trigger language plpgsql as $$
begin
    if public.content_problem(new.address || E'\n' || new.landlord) is not null then
        raise exception 'That building name or address is not allowed.' using errcode = 'check_violation';
    end if;
    return new;
end $$;

drop trigger if exists properties_check_content on public.properties;
create trigger properties_check_content before insert or update on public.properties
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

-- A new account can't flood the app.
create or replace function public.limit_new_reviews() returns trigger
language plpgsql security definer set search_path = public as $$
begin
    if auth.uid() is not null
       and not exists (select 1 from public.reviews where id = new.id)
       and (select count(*) from public.reviews
            where author_id = auth.uid() and created_at > now() - interval '1 day') >= 5 then
        raise exception 'You can post up to 5 reviews a day.' using errcode = 'check_violation';
    end if;
    return new;
end $$;

drop trigger if exists reviews_limit on public.reviews;
create trigger reviews_limit before insert on public.reviews
    for each row execute function public.limit_new_reviews();

-- A verified badge covers the text that was checked, so an edit by the author removes it.
create or replace function public.reset_verification_on_edit() returns trigger language plpgsql as $$
begin
    if current_user = 'authenticated'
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
    appeal        text check (length(appeal) <= 2000),
    created_at    timestamptz not null default now(),
    decided_at    timestamptz,
    unique (review_id, filed_by)
);

create table if not exists public.review_replies (
    review_id uuid primary key references public.reviews (id) on delete cascade,
    body      text not null check (length(body) between 1 and 2000),
    posted_at timestamptz not null default now()
);

create or replace function public.require_moderator() returns void
language plpgsql security definer set search_path = public as $$
begin
    -- No user id means the database dashboard or the service_role key; the app always has one.
    if auth.uid() is not null and not exists (select 1 from moderators where user_id = auth.uid()) then
        raise exception 'Moderators only.' using errcode = 'insufficient_privilege';
    end if;
end $$;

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

create or replace function public.moderate_review(p_review uuid, p_action text, p_reason text) returns void
language plpgsql security definer set search_path = public as $$
begin
    perform require_moderator();
    if p_action not in ('hide', 'restore', 'verify', 'reject') or coalesce(trim(p_reason), '') = '' then
        raise exception 'Give an action (hide, restore, verify, reject) and a reason.' using errcode = 'check_violation';
    end if;
    perform set_config('app.reason', p_reason, true);
    update reviews set
        status       = case p_action when 'hide' then 'hidden' when 'restore' then 'visible' else status end,
        verification = case p_action when 'verify' then 'Verified' when 'reject' then 'Rejected' else verification end
    where id = p_review;
    if not found then raise exception 'No such review.' using errcode = 'no_data_found'; end if;
end $$;

-- What needs a moderator, oldest first. No author ids.
create or replace function public.moderation_queue()
returns table (review_id uuid, property_key text, pros text, cons text, status text,
               reports bigint, report_reasons text[], open_dispute bigint, dispute_reason text, appeal text)
language plpgsql security definer set search_path = public as $$
begin
    perform require_moderator();
    return query
        select r.id, r.property_key, r.pros, r.cons, r.status,
               (select count(*) from review_reports x where x.review_id = r.id),
               (select array_agg(distinct x.reason) from review_reports x where x.review_id = r.id),
               d.id, d.reason, d.appeal
        from reviews r
        left join lateral (select * from disputes x
                           where x.review_id = r.id and x.status in ('received', 'appealed')
                           order by x.created_at limit 1) d on true
        where d.id is not null
           or (r.status = 'visible' and exists (select 1 from review_reports x where x.review_id = r.id))
        order by coalesce(d.created_at, (select min(x.created_at) from review_reports x where x.review_id = r.id));
end $$;

create or replace function public.post_reply(p_review uuid, p_body text, p_reason text) returns void
language plpgsql security definer set search_path = public as $$
begin
    perform require_moderator();
    if content_problem(p_body) is not null or coalesce(trim(p_reason), '') = '' then
        raise exception 'The reply breaks the rules, or no reason was given.' using errcode = 'check_violation';
    end if;
    insert into review_replies (review_id, body) values (p_review, trim(p_body))
        on conflict (review_id) do update set body = excluded.body, posted_at = now();
    insert into moderation_log (moderator, review_id, action, reason) values (auth.uid(), p_review, 'reply', p_reason);
end $$;

create or replace function public.decide_dispute(p_dispute bigint, p_remove boolean, p_note text) returns void
language plpgsql security definer set search_path = public as $$
declare
    d disputes;
begin
    perform require_moderator();
    select * into d from disputes where id = p_dispute for update;
    if d.id is null or d.status not in ('received', 'appealed') then
        raise exception 'No open dispute with that number.' using errcode = 'check_violation';
    end if;
    if coalesce(trim(p_note), '') = '' then
        raise exception 'Write the reason for the decision.' using errcode = 'check_violation';
    end if;
    perform moderate_review(d.review_id, case when p_remove then 'hide' else 'restore' end, p_note);
    update disputes set
        status = case when d.status = 'appealed' then 'appeal_' else '' end || case when p_remove then 'removed' else 'kept' end,
        decision_note = p_note,
        decided_at = now()
    where id = p_dispute;
end $$;

-- One appeal: by the person who filed it if the review was kept, or by its author if it was removed.
create or replace function public.appeal_dispute(p_dispute bigint, p_text text) returns void
language plpgsql security definer set search_path = public as $$
declare
    d disputes;
    author uuid;
begin
    select * into d from disputes where id = p_dispute for update;
    select author_id into author from reviews where id = d.review_id;
    if auth.uid() is null or d.id is null or d.appeal is not null
       or not ((d.status = 'kept' and d.filed_by = auth.uid()) or (d.status = 'removed' and author = auth.uid())) then
        raise exception 'There is nothing here for you to appeal.' using errcode = 'insufficient_privilege';
    end if;
    if length(coalesce(trim(p_text), '')) < 10 then
        raise exception 'Explain your appeal in a sentence or two.' using errcode = 'check_violation';
    end if;
    update disputes set status = 'appealed', appeal = left(trim(p_text), 2000) where id = p_dispute;
end $$;

-- Decisions on disputes about your own reviews. It never says who filed them or why.
create or replace function public.my_review_notices()
returns table (dispute_id bigint, review_id uuid, status text, note text)
language sql stable security definer set search_path = public as $$
    select d.id, d.review_id, d.status, d.decision_note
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

drop policy if exists "accept rules" on public.rule_acceptances;
create policy "accept rules" on public.rule_acceptances
    for insert to authenticated with check (user_id = auth.uid());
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

-- A new building would otherwise announce "someone just reviewed this" before the review is public, so the app
-- reads buildings through public_properties below. This policy only lets the app's upsert work.
drop policy if exists "read properties" on public.properties;
create policy "read properties" on public.properties
    for select to authenticated using (created_by = auth.uid());

drop policy if exists "add properties" on public.properties;
create policy "add properties" on public.properties
    for insert to authenticated with check (created_by = auth.uid());

drop policy if exists "read visible or own reviews" on public.reviews;
drop policy if exists "read own reviews" on public.reviews;
create policy "read own reviews" on public.reviews
    for select to authenticated using (author_id = auth.uid());

drop policy if exists "write own reviews" on public.reviews;
create policy "write own reviews" on public.reviews
    for insert to authenticated with check (author_id = auth.uid() and exists (
        select 1 from public.rule_acceptances a where a.user_id = auth.uid() and a.version >= public.rules_version()));

drop policy if exists "edit own reviews" on public.reviews;
create policy "edit own reviews" on public.reviews
    for update to authenticated using (author_id = auth.uid()) with check (author_id = auth.uid());

drop policy if exists "delete own reviews" on public.reviews;
create policy "delete own reviews" on public.reviews
    for delete to authenticated using (author_id = auth.uid());

drop policy if exists "file reports" on public.review_reports;
create policy "file reports" on public.review_reports
    for insert to authenticated with check (reporter_id = auth.uid());
-- No select policy on review_reports: only the dashboard / service_role can read them.

-- Column privileges: the app can't set verification, status or dates itself ------

revoke all on public.properties, public.reviews, public.review_reports, public.rule_acceptances,
    public.blocked_terms, public.moderators, public.moderation_log, public.disputes, public.review_replies
    from anon, authenticated;

grant select (user_id, version), insert (version) on public.rule_acceptances to authenticated;
grant select (id, review_id, role, reason, status, decision_note, appeal, created_at),
      insert (review_id, role, reason) on public.disputes to authenticated;

-- Supabase lets every role call new functions unless told otherwise.
revoke all on function public.require_moderator(), public.moderate_review(uuid, text, text), public.moderation_queue(),
    public.post_reply(uuid, text, text), public.decide_dispute(bigint, boolean, text),
    public.appeal_dispute(bigint, text), public.my_review_notices(), public.delete_my_account(),
    public.content_problem(text), public.is_published(uuid)
    from public, anon, authenticated;
grant execute on function public.moderate_review(uuid, text, text), public.moderation_queue(),
    public.post_reply(uuid, text, text), public.decide_dispute(bigint, boolean, text),
    public.appeal_dispute(bigint, text), public.my_review_notices(), public.delete_my_account(),
    public.content_problem(text), public.is_published(uuid)
    to authenticated;

-- created_by and created_at stay hidden: whoever added a building usually wrote its first review.
grant select (address_key) on public.properties to authenticated;
grant insert (address_key, address, landlord) on public.properties to authenticated;

-- The app reads everyone's reviews through public_reviews below. Saving is an upsert, which needs to read back
-- the columns it writes; the row policy above limits that to the person's own reviews.
grant select (id, property_key, maintenance, communication, habitability, lease_fairness,
              pros, cons, tenancy_status, tags, would_rent_again, proof_type), delete
    on public.reviews to authenticated;
grant insert (id, property_key, maintenance, communication, habitability, lease_fairness,
              pros, cons, tenancy_status, tags, would_rent_again, proof_type)
    on public.reviews to authenticated;
-- id and property_key are listed because the app saves with an upsert, which re-sends them unchanged.
grant update (id, property_key, maintenance, communication, habitability, lease_fairness,
              pros, cons, tenancy_status, tags, would_rent_again, proof_type)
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
           p.body as reply
    from public.reviews r
    left join public.review_replies p on p.review_id = r.id
    where (r.status = 'visible' and r.publish_at <= now()) or r.author_id = auth.uid()
    order by r.id;   -- ids are random; insertion order would put one renter's reviews side by side

create or replace view public.public_properties with (security_barrier = true) as
    select b.address_key, b.address, b.landlord
    from public.properties b
    where b.created_by = auth.uid()
       or exists (select 1 from public.reviews r
                  where r.property_key = b.address_key and r.status = 'visible' and r.publish_at <= now())
    order by b.address_key;

revoke all on public.public_reviews, public.public_properties from public, anon, authenticated;
grant select on public.public_reviews, public.public_properties to authenticated;

-- Moderation (database dashboard or a moderator account):
--   select * from moderation_queue();
--   select moderate_review('<review id>', 'hide', 'why');        -- or restore, verify, reject
--   select decide_dispute(<number>, true, 'why');                -- true removes the review
--   select post_reply('<review id>', 'the company''s words', 'how you checked who sent it');
-- Make yourself a moderator from the app: insert into moderators values ('<your user id>');
