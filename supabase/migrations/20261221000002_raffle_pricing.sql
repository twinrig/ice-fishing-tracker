-- Raffle ticket pricing (Dec 21, 2026): 1 for $20, 3 for $40, 10 for $100.
--  * Adds raffle_purchases.amount_dollars (whole dollars; the repo has no cents convention).
--  * Adds private.raffle_price_dollars(q) with the bundle formula used by the web and desktop apps:
--      tens = q / 10, rem = q % 10,
--      rem_dollars = min(100, (rem / 3) * 40 + (rem % 3) * 20),
--      total = tens * 100 + rem_dollars
--  * purchase_raffle_tickets() stores the price on each purchase row and returns it as amount_dollars.
--    Signature is unchanged: callers still pass only (p_participant_id, p_quantity).

alter table public.raffle_purchases
  add column if not exists amount_dollars integer not null default 0
  check (amount_dollars >= 0);

comment on column public.raffle_purchases.amount_dollars is
  'Price charged for this purchase in whole dollars (1 for $20, 3 for $40, 10 for $100; bundles applied within the purchase).';

create or replace function private.raffle_price_dollars(p_quantity integer)
returns integer
language sql
immutable
set search_path = ''
as $$
  select case
    when p_quantity is null or p_quantity < 1 then 0
    else (p_quantity / 10) * 100
         + least(100, ((p_quantity % 10) / 3) * 40 + ((p_quantity % 10) % 3) * 20)
  end;
$$;
revoke all on function private.raffle_price_dollars(integer) from public, anon, authenticated;

-- Backfill any purchases recorded before pricing existed (0 rows as of Dec 21, 2026).
update public.raffle_purchases
   set amount_dollars = private.raffle_price_dollars(quantity)
 where amount_dollars = 0;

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
  v_amount int;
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

  v_amount := private.raffle_price_dollars(p_quantity);

  insert into public.raffle_purchases (tournament_id, participant_id, quantity, amount_dollars, created_by)
  values (v_tid, p_participant_id, p_quantity, v_amount, auth.uid())
  returning id, purchased_at into v_purchase_id, v_at;

  return jsonb_build_object(
    'id', v_purchase_id,
    'tournament_id', v_tid,
    'participant_id', p_participant_id,
    'participant_code', v_code,
    'display_name', v_name,
    'quantity', p_quantity,
    'amount_dollars', v_amount,
    'raffle_tickets', v_total,
    'purchased_at', v_at
  );
end $$;

revoke all on function private.purchase_raffle_tickets(uuid, int) from public, anon, authenticated;
grant execute on function private.purchase_raffle_tickets(uuid, int) to authenticated;
