-- Raffle tickets & raffle prize winners (Dec 21, 2026)
--  * Adds participants.raffle_tickets (running total per participant).
--  * Adds raffle_purchases audit log + atomic purchase_raffle_tickets() RPC so
--    concurrent stations never lose ticket counts.
--  * Adds raffle_winners table (public read for Leaderboard / Big Screen, admin-only write),
--    wired into tournaments.data_version and private.leaderboard().

------------------------------------------------------------------------------
-- 1) Participants: running total of purchased raffle tickets
------------------------------------------------------------------------------
alter table public.participants
  add column if not exists raffle_tickets int not null default 0
  check (raffle_tickets >= 0);

comment on column public.participants.raffle_tickets is
  'Running total of raffle tickets purchased by this participant (incremented atomically via purchase_raffle_tickets).';

------------------------------------------------------------------------------
-- 2) Raffle purchases audit log (staff only)
------------------------------------------------------------------------------
create table if not exists public.raffle_purchases (
  id             uuid primary key default gen_random_uuid(),
  tournament_id  uuid not null references public.tournaments(id) on delete cascade,
  participant_id uuid not null,
  quantity       int not null check (quantity between 1 and 500),
  purchased_at   timestamptz not null default now(),
  created_by     uuid default auth.uid(),
  foreign key (participant_id, tournament_id) references public.participants(id, tournament_id) on delete cascade
);

create index if not exists raffle_purchases_tournament_idx
  on public.raffle_purchases (tournament_id, purchased_at desc);

create index if not exists raffle_purchases_participant_idx
  on public.raffle_purchases (participant_id);

comment on table public.raffle_purchases is
  'Audit log of each raffle ticket purchase; participants.raffle_tickets stores the running total.';

revoke all on public.raffle_purchases from anon;
grant select, insert on public.raffle_purchases to authenticated;

alter table public.raffle_purchases enable row level security;

create policy "staff read raffle purchases" on public.raffle_purchases
  for select to authenticated
  using ((select private.has_role(array['normal'])));

create policy "staff insert raffle purchases" on public.raffle_purchases
  for insert to authenticated
  with check ((select private.has_role(array['normal'])));

------------------------------------------------------------------------------
-- 3) Atomic raffle purchase RPC (staff only)
------------------------------------------------------------------------------
create or replace function private.purchase_raffle_tickets(
  p_participant_id uuid,
  p_quantity int
)
returns jsonb
language plpgsql
security definer
set search_path = ''
as $$
declare
  v_tid uuid;
  v_total int;
  v_code text;
  v_name text;
  v_purchase_id uuid;
  v_at timestamptz;
begin
  if not private.has_role(array['normal']) then
    raise exception 'Not allowed' using errcode = '42501';
  end if;
  if p_quantity is null or p_quantity < 1 or p_quantity > 500 then
    raise exception 'Quantity must be between 1 and 500';
  end if;

  update public.participants
     set raffle_tickets = raffle_tickets + p_quantity,
         updated_at = now(),
         updated_by = auth.uid()
   where id = p_participant_id
   returning tournament_id, raffle_tickets, participant_code, display_name
        into v_tid, v_total, v_code, v_name;

  if not found then
    raise exception 'Participant not found';
  end if;

  insert into public.raffle_purchases (tournament_id, participant_id, quantity, created_by)
  values (v_tid, p_participant_id, p_quantity, auth.uid())
  returning id, purchased_at into v_purchase_id, v_at;

  return jsonb_build_object(
    'id', v_purchase_id,
    'tournament_id', v_tid,
    'participant_id', p_participant_id,
    'participant_code', v_code,
    'display_name', v_name,
    'quantity', p_quantity,
    'raffle_tickets', v_total,
    'purchased_at', v_at
  );
end $$;

create or replace function public.purchase_raffle_tickets(
  p_participant_id uuid,
  p_quantity int
)
returns jsonb
language sql
volatile
security invoker
set search_path = ''
as $$
  select private.purchase_raffle_tickets(p_participant_id, p_quantity);
$$;

revoke all on function private.purchase_raffle_tickets(uuid, int) from public, anon, authenticated;
grant execute on function private.purchase_raffle_tickets(uuid, int) to authenticated;

revoke all on function public.purchase_raffle_tickets(uuid, int) from public, anon;
grant execute on function public.purchase_raffle_tickets(uuid, int) to authenticated;

------------------------------------------------------------------------------
-- 4) Raffle prize winners (public read, admin-only write)
------------------------------------------------------------------------------
create table if not exists public.raffle_winners (
  id             uuid primary key default gen_random_uuid(),
  tournament_id  uuid not null references public.tournaments(id) on delete cascade,
  winner_name    text not null check (length(btrim(winner_name)) between 1 and 120),
  prize_name     text not null check (length(btrim(prize_name)) between 1 and 160),
  participant_id uuid,
  created_at     timestamptz not null default now(),
  created_by     uuid default auth.uid(),
  updated_at     timestamptz not null default now(),
  updated_by     uuid,
  foreign key (participant_id, tournament_id) references public.participants(id, tournament_id) on delete set null (participant_id)
);

create index if not exists raffle_winners_tournament_idx
  on public.raffle_winners (tournament_id, created_at desc);

create index if not exists raffle_winners_participant_idx
  on public.raffle_winners (participant_id)
  where participant_id is not null;

comment on table public.raffle_winners is
  'Raffle prize winners entered by admins and displayed on the public Leaderboard and Big Screen.';

create or replace function private.raffle_winners_before_update()
returns trigger
language plpgsql
set search_path = ''
as $$
begin
  if new.tournament_id <> old.tournament_id then
    raise exception 'tournament_id cannot be changed';
  end if;
  new.updated_at := now();
  new.updated_by := auth.uid();
  return new;
end $$;

drop trigger if exists raffle_winners_before_update on public.raffle_winners;
create trigger raffle_winners_before_update
  before update on public.raffle_winners
  for each row execute function private.raffle_winners_before_update();

drop trigger if exists raffle_winners_bump on public.raffle_winners;
create trigger raffle_winners_bump
  after insert or update or delete on public.raffle_winners
  for each row execute function private.bump_tournament_version();

grant select on public.raffle_winners to anon, authenticated;
grant insert, update, delete on public.raffle_winners to authenticated;

alter table public.raffle_winners enable row level security;

create policy "public read raffle winners" on public.raffle_winners
  for select to anon, authenticated
  using (exists (
    select 1 from public.tournaments t
    where t.id = tournament_id
      and (t.public_visible or (select private.is_staff()))
  ));

create policy "admin insert raffle winners" on public.raffle_winners
  for insert to authenticated
  with check ((select private.has_role(array['admin'])));

create policy "admin update raffle winners" on public.raffle_winners
  for update to authenticated
  using ((select private.has_role(array['admin'])))
  with check ((select private.has_role(array['admin'])));

create policy "admin delete raffle winners" on public.raffle_winners
  for delete to authenticated
  using ((select private.has_role(array['admin'])));

do $$
begin
  if not exists (
    select 1 from pg_publication_tables
    where pubname = 'supabase_realtime'
      and schemaname = 'public'
      and tablename = 'raffle_winners'
  ) then
    alter publication supabase_realtime add table public.raffle_winners;
  end if;
end $$;

------------------------------------------------------------------------------
-- 5) Include raffle_winners in private.leaderboard() public RPC
------------------------------------------------------------------------------
create or replace function private.leaderboard(p_tournament_id uuid, p_known_version bigint)
returns jsonb language plpgsql stable security definer set search_path = '' as $$
declare
  t public.tournaments%rowtype;
  s record;
  g text;
  v_youth jsonb := '[]'::jsonb;
  v_species jsonb := '[]'::jsonb;
  v_raffle jsonb := '[]'::jsonb;
begin
  if p_tournament_id is null then
    select * into t from public.tournaments
      where public_visible
      order by (status = 'active') desc, year desc, created_at desc limit 1;
  else
    select * into t from public.tournaments where id = p_tournament_id and public_visible;
  end if;
  if not found then
    return jsonb_build_object('error', 'not_found');
  end if;
  if p_known_version is not null and p_known_version = t.data_version then
    return jsonb_build_object('v', t.data_version, 'unchanged', true);
  end if;

  foreach g in array coalesce(t.age_groups, '{}') loop
    v_youth := v_youth || jsonb_build_array(jsonb_build_object('name', g, 'rows', private.best_fish_rows(t.id, null, g, null)));
  end loop;
  for s in select sp.id, sp.name from public.species sp where sp.tournament_id = t.id order by sp.sort_order, sp.name loop
    v_species := v_species || jsonb_build_array(jsonb_build_object('name', s.name, 'rows', private.best_fish_rows(t.id, s.id, null, null)));
  end loop;

  select coalesce(jsonb_agg(
    jsonb_build_object(
      'id', rw.id,
      'winner_name', rw.winner_name,
      'prize_name', rw.prize_name,
      'created_at', rw.created_at
    ) order by rw.created_at desc, rw.id desc
  ), '[]'::jsonb)
  into v_raffle
  from public.raffle_winners rw
  where rw.tournament_id = t.id;

  return jsonb_build_object(
    'v', t.data_version,
    'tournament', jsonb_build_object('id', t.id, 'name', t.name, 'year', t.year, 'status', t.status,
                                     'header_image_url', t.header_image_url,
                                     'age_group_prizes', coalesce(t.age_group_prizes, '{}'::jsonb),
                                     'screen', jsonb_build_object('scroll_speed', t.screen_scroll_speed, 'pause_seconds', t.screen_pause_seconds)),
    'generated_at', now(),
    'raffle_winners', v_raffle,
    'boards', jsonb_build_array(
      jsonb_build_object('key', 'overall', 'title', 'Overall', 'rows', private.best_fish_rows(t.id, null, null, null)),
      jsonb_build_object('key', 'youth', 'title', 'Youth Divisions', 'rows', '[]'::jsonb, 'groups', v_youth),
      jsonb_build_object('key', 'species', 'title', 'Species', 'rows', '[]'::jsonb, 'groups', v_species)));
end $$;
revoke all on function private.leaderboard(uuid, bigint) from public;
grant execute on function private.leaderboard(uuid, bigint) to anon, authenticated;
