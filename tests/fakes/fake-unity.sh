#!/usr/bin/env bash
# Faux Unity Editor pour les tests (Linux) : imite le mode batch sans rien compiler.
# - -logFile <f>       : écrit un journal
# - -executeMethod M   : DemoSceneBuilder.Build crée scène et prefab ; DashSetup.Apply ajoute PlayerDash une seule fois
# - -runTests          : écrit un résultat NUnit dans -testResults (échec simulé si FAKE_UNITY_FAIL_TESTS existe dans le projet)
# Une erreur de compilation est simulée si Assets/Scripts/BROKEN.cs existe.
set -u
project=""; log=""; method=""; results=""; tests=0
while [ $# -gt 0 ]; do
  case "$1" in
    -projectPath) project="$2"; shift ;;
    -logFile) log="$2"; shift ;;
    -executeMethod) method="$2"; shift ;;
    -testResults) results="$2"; shift ;;
    -runTests) tests=1 ;;
  esac
  shift
done
say() { [ -n "$log" ] && echo "$1" >> "$log"; }
say "Fake Unity — projet $project"
if [ -f "$project/Assets/Scripts/BROKEN.cs" ]; then
  say "Assets/Scripts/BROKEN.cs(3,1): error CS1002: ; expected"
  exit 1
fi
# Comme Unity : génère un .meta pour chaque script qui n'en a pas.
find "$project/Assets" -name '*.cs' | while read -r f; do [ -f "$f.meta" ] || printf 'fileFormatVersion: 2\nguid: %s\n' "$(echo "$f" | md5sum | cut -c1-32)" > "$f.meta"; done
case "$method" in
  WorkshopDemo.EditorTools.DemoSceneBuilder.Build)
    mkdir -p "$project/Assets/Scenes" "$project/Assets/Prefabs"
    echo "scene" > "$project/Assets/Scenes/Demo.unity"
    echo "prefab: Player" > "$project/Assets/Prefabs/Player.prefab" ;;
  WorkshopDemo.EditorTools.Workshop.DashSetup.Apply)
    grep -q PlayerDash "$project/Assets/Prefabs/Player.prefab" 2>/dev/null || echo "component: PlayerDash" >> "$project/Assets/Prefabs/Player.prefab" ;;
  NonIdempotent.Apply)
    echo "ligne $(date +%s%N)" >> "$project/Assets/Prefabs/Player.prefab" ;;
  "") ;;
  *) say "executeMethod introuvable : $method"; exit 1 ;;
esac
if [ "$tests" = 1 ] && [ -n "$results" ]; then
  failed=0; [ -f "$project/FAKE_UNITY_FAIL_TESTS" ] && failed=1
  cat > "$results" <<XML
<?xml version="1.0" encoding="utf-8"?>
<test-run id="2" testcasecount="7" result="$([ $failed = 1 ] && echo Failed || echo Passed)" total="7" passed="$((7 - failed))" failed="$failed" skipped="0">
  <test-suite type="Assembly" name="WorkshopDemo.Tests.EditMode.dll">
    <test-case name="SecondDash_IsBlocked_UntilCooldownElapsed" fullname="WorkshopDemo.Tests.DashCooldownTests.SecondDash_IsBlocked_UntilCooldownElapsed" result="$([ $failed = 1 ] && echo Failed || echo Passed)" />
  </test-suite>
</test-run>
XML
  [ $failed = 1 ] && exit 2
fi
exit 0
