-- Per-age-group prizes (Dec 2026).
--  * tournaments.age_group_prizes: {"Adult": {"count": 15, "prizes": ["Prize Winner", ...]}, "Kids 12 & Under": {...}}.
--    Keys are the youth division names plus "Adult" (anglers who are in Overall only). Missing key / {} = no prizes.
--  * get_leaderboard returns age_group_prizes, and adds an "Adult" section (Overall-only anglers) to the
--    Youth Divisions board so Adult prizes have a board. Existing sections are unchanged.
-- Backward compatible: older app versions ignore the new field and just show one more section.

alter table public.tournaments
  add column if not exists age_group_prizes jsonb not null default '{}'::jsonb;
alter table public.tournaments drop constraint if exists tournaments_age_group_prizes_object;
alter table public.tournaments add constraint tournaments_age_group_prizes_object
  check (jsonb_typeof(age_group_prizes) = 'object');
comment on column public.tournaments.age_group_prizes is
  'Prizes per age group: {"Adult" | <youth division>: {"count": n, "prizes": [text for place 1..n]}}. {} = none.';

-- Prize edits must reach public boards / big screens (bump data_version like the other board settings).
create or replace function private.tournaments_before_update()
returns trigger language plpgsql set search_path = '' as $$
begin
  if (new.name, new.year, new.event_date, new.status, new.public_visible, new.age_groups, new.age_group_ranges,
      new.screen_scroll_speed, new.screen_pause_seconds, new.header_image_url, new.age_group_prizes)
     is distinct from (old.name, old.year, old.event_date, old.status, old.public_visible, old.age_groups, old.age_group_ranges,
      old.screen_scroll_speed, old.screen_pause_seconds, old.header_image_url, old.age_group_prizes) then
    new.updated_at := now();
    new.updated_by := auth.uid();
    new.data_version := greatest(new.data_version, old.data_version + 1);
  end if;
  return new;
end $$;
revoke all on function private.tournaments_before_update() from public, anon, authenticated;

-- Mirrors the apps' Divisions.OverallOnlyAge(): age is above every youth division that has a range,
-- and every such division has an upper limit.
create or replace function private.overall_only_age(p_tournament_id uuid, p_age int)
returns boolean language sql stable security definer set search_path = '' as $$
  select p_age is not null and exists (
    select 1 from public.tournaments t
     where t.id = p_tournament_id
       and exists (select 1 from unnest(coalesce(t.age_groups, '{}')) g
                    where (t.age_group_ranges -> g ->> 'min') is not null or (t.age_group_ranges -> g ->> 'max') is not null)
       and not exists (select 1 from unnest(coalesce(t.age_groups, '{}')) g
                        where ((t.age_group_ranges -> g ->> 'min') is not null or (t.age_group_ranges -> g ->> 'max') is not null)
                          and (t.age_group_ranges -> g ->> 'max') is null)
       and p_age > (select max((t.age_group_ranges -> g ->> 'max')::int) from unnest(coalesce(t.age_groups, '{}')) g)
  );
$$;
revoke all on function private.overall_only_age(uuid, int) from public, anon, authenticated;

-- Same ranking as private.best_fish_rows, restricted to Adult = Overall-only anglers (no youth division,
-- age known, older than every youth division).
create or replace function private.best_fish_rows_adult(p_tournament_id uuid)
returns jsonb language sql stable security definer set search_path = '' as $$
  select coalesce(jsonb_agg(jsonb_build_object(
            'rank', r.rnk, 'name', r.display_name, 'species', r.species, 'lbs', r.weight_lbs,
            'weighed_at', r.weighed_at)
          order by r.rnk), '[]'::jsonb)
  from (
    select row_number() over (
             order by b.weight_lbs desc, b.weighed_at, b.ticket_no, p.display_name
           ) as rnk,
           p.display_name, s.name as species, b.weight_lbs, b.weighed_at
    from (
      select distinct on (c.participant_id)
             c.participant_id, c.species_id, c.weight_lbs, c.weighed_at, c.ticket_no
        from public.catches c
       where c.tournament_id = p_tournament_id and c.status = 'active'
       order by c.participant_id, c.weight_lbs desc, c.weighed_at, c.ticket_no
    ) b
    join public.participants p on p.id = b.participant_id
    left join public.species s on s.id = b.species_id
    where p.age_group is null and private.overall_only_age(p_tournament_id, p.age)
    order by b.weight_lbs desc, b.weighed_at, b.ticket_no, p.display_name
  ) r;
$$;
revoke all on function private.best_fish_rows_adult(uuid) from public, anon, authenticated;

create or replace function private.leaderboard(p_tournament_id uuid, p_known_version bigint)
returns jsonb language plpgsql stable security definer set search_path = '' as $$
declare
  t public.tournaments%rowtype;
  s record;
  g text;
  v_youth jsonb := '[]'::jsonb;
  v_species jsonb := '[]'::jsonb;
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

  if not ('Adult' = any (coalesce(t.age_groups, '{}'))) then
    v_youth := v_youth || jsonb_build_array(jsonb_build_object('name', 'Adult', 'rows', private.best_fish_rows_adult(t.id)));
  end if;
  foreach g in array coalesce(t.age_groups, '{}') loop
    v_youth := v_youth || jsonb_build_array(jsonb_build_object('name', g, 'rows', private.best_fish_rows(t.id, null, g, null)));
  end loop;
  for s in select sp.id, sp.name from public.species sp where sp.tournament_id = t.id order by sp.sort_order, sp.name loop
    v_species := v_species || jsonb_build_array(jsonb_build_object('name', s.name, 'rows', private.best_fish_rows(t.id, s.id, null, null)));
  end loop;

  return jsonb_build_object(
    'v', t.data_version,
    'tournament', jsonb_build_object('id', t.id, 'name', t.name, 'year', t.year, 'status', t.status,
                                     'header_image_url', t.header_image_url,
                                     'age_group_prizes', coalesce(t.age_group_prizes, '{}'::jsonb),
                                     'screen', jsonb_build_object('scroll_speed', t.screen_scroll_speed, 'pause_seconds', t.screen_pause_seconds)),
    'generated_at', now(),
    'boards', jsonb_build_array(
      jsonb_build_object('key', 'overall', 'title', 'Overall', 'rows', private.best_fish_rows(t.id, null, null, null)),
      jsonb_build_object('key', 'youth', 'title', 'Youth Divisions', 'rows', '[]'::jsonb, 'groups', v_youth),
      jsonb_build_object('key', 'species', 'title', 'Species', 'rows', '[]'::jsonb, 'groups', v_species)));
end $$;
revoke all on function private.leaderboard(uuid, bigint) from public;
grant execute on function private.leaderboard(uuid, bigint) to anon, authenticated;
