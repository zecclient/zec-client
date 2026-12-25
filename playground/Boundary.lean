import Std.Internal.UV.TCP

def main : IO Unit := do
  if (← IO.getEnv "ZEC_PLAYGROUND_CANARY").isSome then throw (IO.userError "environment")
  let outside ← try
      let _ ← IO.FS.readFile "CANARY_PATH"
      pure true
    catch _ => pure false
  if outside then throw (IO.userError "read")
  let wrote ← try
      IO.FS.writeFile "forbidden" "test"
      pure true
    catch _ => pure false
  if wrote then throw (IO.userError "write")
  let connected ← try
      let sock ← Std.Internal.UV.TCP.Socket.new
      let p ← sock.connect (.v4 ⟨.ofParts 127 0 0 1, CANARY_PORT⟩)
      match p.result?.get with
      | some (.ok _) => pure true
      | _ => pure false
    catch _ => pure false
  if connected then throw (IO.userError "loopback")
  IO.println "denials checked"
