-- Remove Adult leaderboard category & wire Overall / Youth / Panfish prizes (Dec 18, 2026).
--  * Removes the synthetic "Adult" board from private.leaderboard() so only Overall (Open),
--    youth divisions (Kids 12 & Under, Teenage 13 to 17), and Species boards appear.
--    Adult remains a valid participant age status for registration/weigh-in (Overall + Species).
--  * Keeps tournaments.age_group_prizes jsonb for all leaderboard prizes:
--    keys are "Overall", each youth division name, and each species name.
--  * Sets the approved prize structure on New Tourny2 (removing "Adult" prizes).

comment on column public.tournaments.age_group_prizes is
  'Leaderboard prizes keyed by board/section name ("Overall", youth division, or species): {<name>: {"count": n, "prizes": [text for place 1..n]}}. {} = none.';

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

-- Apply approved Dec 18, 2026 prize structure to New Tourny2 (bumps data_version via trigger).
update public.tournaments
set age_group_prizes = jsonb_build_object(
  'Overall', jsonb_build_object(
    'count', 20,
    'prizes', jsonb_build_array(
      '$5,000',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner'
    )
  ),
  'Kids 12 & Under', jsonb_build_object(
    'count', 15,
    'prizes', jsonb_build_array(
      '$750', '$400', '$350',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner',
      'Prize Winner', 'Prize Winner'
    )
  ),
  'Teenage 13 to 17', jsonb_build_object(
    'count', 15,
    'prizes', jsonb_build_array(
      '$750', '$400', '$350',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner',
      'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner', 'Prize Winner',
      'Prize Winner', 'Prize Winner'
    )
  ),
  'Crappie', jsonb_build_object('count', 1, 'prizes', jsonb_build_array('Prize Winner')),
  'Perch', jsonb_build_object('count', 1, 'prizes', jsonb_build_array('Prize Winner')),
  'Bluegill', jsonb_build_object('count', 1, 'prizes', jsonb_build_array('Prize Winner'))
)
where id = 'ac2d7a86-45c3-4c02-8fec-df37c22f195c';
