import Init

-- The local decoder must supply exactly two shielded outputs. Receiver 1
-- denotes the requested address, 2 denotes wallet change and 3 is unknown.
def approve (funds amount cap fee r1 v1 r2 v2 : Nat) : Bool :=
  decide (funds ≤ 2100000000000000 ∧ 0 < amount ∧ 0 < fee ∧ fee ≤ cap ∧
    amount + fee < funds ∧
    ((r1 = 1 ∧ v1 = amount ∧ r2 = 2 ∧ v2 = funds - amount - fee) ∨
     (r2 = 1 ∧ v2 = amount ∧ r1 = 2 ∧ v1 = funds - amount - fee)))

theorem conserved (f a c k p x q y : Nat) (h : approve f a c k p x q y = true) :
    x + y + k = f ∧ k ≤ c ∧ ((p = 1 ∧ x = a ∧ q = 2) ∨ (q = 1 ∧ y = a ∧ p = 2)) := by
  simp only [approve, decide_eq_true_eq] at h
  rcases h with ⟨_, _, _, _, _, h | h⟩ <;> omega

#print axioms conserved

def main (args : List String) : IO Unit := do
  let cross := args == ["--compare"]
  let input ← if cross then (← IO.getStdin).readToEnd else IO.FS.readFile "fixtures/payments.txt"
  let mut count := 0
  for line in input.splitOn "\n" do
    if line.trimAscii.isEmpty then continue
    let some [f,a,c,k,p,x,q,y,e] := (line.trimAscii.toString.splitOn " ").mapM String.toNat?
      | throw (IO.userError "bad payment row")
    unless (approve f a c k p x q y).toNat == e do
      throw (IO.userError s!"payment mismatch on row {count + 1}")
    count := count + 1
  unless count == (if cross then 10500 else 15) do throw (IO.userError "missing cases")
  IO.println s!"{count} payment cases matched"
