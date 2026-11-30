-- Tie-breaker: at equal weight, the earlier original weigh-in (catches.weighed_at) wins a better, unique rank.
-- Ticket edits keep weighed_at unchanged (see private.catches_before_write / ticket history). Also include
-- weighed_at on each leaderboard row so the public board and big screen can show the time.

create or replace function private.best_fish_rows(p_tournament_id uuid, p_species_id uuid, p_age_group text, p_top_n int)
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
         and (p_species_id is null or c.species_id = p_species_id)
       order by c.participant_id, c.weight_lbs desc, c.weighed_at, c.ticket_no
    ) b
    join public.participants p on p.id = b.participant_id
    left join public.species s on s.id = b.species_id
    where p_age_group is null or p.age_group = p_age_group
    order by b.weight_lbs desc, b.weighed_at, b.ticket_no, p.display_name
    limit p_top_n
  ) r;
$$;

-- Force public / TV clients to refetch so they pick up weighed_at and the new ranks.
update public.tournaments set data_version = data_version + 1;
