-- Rate My Landlord: shared reviews on Supabase.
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

-- Row-level security ---------------------------------------------------------

alter table public.properties     enable row level security;
alter table public.reviews        enable row level security;
alter table public.review_reports enable row level security;

drop policy if exists "read properties" on public.properties;
create policy "read properties" on public.properties
    for select to authenticated using (true);

drop policy if exists "add properties" on public.properties;
create policy "add properties" on public.properties
    for insert to authenticated with check (created_by = auth.uid());

drop policy if exists "read visible or own reviews" on public.reviews;
drop policy if exists "read own reviews" on public.reviews;
create policy "read own reviews" on public.reviews
    for select to authenticated using (author_id = auth.uid());

drop policy if exists "write own reviews" on public.reviews;
create policy "write own reviews" on public.reviews
    for insert to authenticated with check (author_id = auth.uid());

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

revoke all on public.properties, public.reviews, public.review_reports from anon, authenticated;

-- created_by and created_at stay hidden: whoever added a building usually wrote its first review.
grant select (address_key, address, landlord) on public.properties to authenticated;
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
-- renter's reviews together and could unmask them) and rounds the date to the month.
-- The view runs with its owner's rights, so it repeats the visible-or-own rule itself.
create or replace view public.public_reviews with (security_barrier = true) as
    select id, property_key, maintenance, communication, habitability, lease_fairness, pros, cons,
           tenancy_status, tags, would_rent_again, verification,
           case when author_id = auth.uid() then proof_type end as proof_type,
           date_trunc('month', created_at at time zone 'utc')::date as created_month,
           coalesce(author_id = auth.uid(), false) as is_mine
    from public.reviews
    where status = 'visible' or author_id = auth.uid()
    order by id;   -- ids are random; insertion order would put one renter's reviews side by side

revoke all on public.public_reviews from public, anon, authenticated;
grant select on public.public_reviews to authenticated;

-- Moderation: in the dashboard, open review_reports, and set reviews.status = 'hidden'
-- (or verification = 'Verified' / 'Rejected' after checking a document).
