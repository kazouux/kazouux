# Conventions du projet de démonstration

- Scripts de jeu dans `Assets/Scripts`, espace de noms `WorkshopDemo`, assembly `WorkshopDemo`.
- Toutes les entrées clavier passent par `DemoInput` (Input Manager). Ajoutez-y les nouvelles actions plutôt que d'appeler `Input` ailleurs.
- `PlayerController` gère le déplacement (CharacterController). Une capacité qui déplace le joueur utilise `Controller.Move` et `InputLocked`.
- Champs réglables : `[SerializeField] private` + `[Tooltip]` en français, `[Min]` si pertinent.
- Outils Editor dans `Assets/Editor` (assembly `WorkshopDemo.Editor`) ; scripts des agents dans `Assets/Editor/Workshop`.
- Scènes et prefabs modifiés uniquement via des scripts Editor idempotents (`PrefabUtility`, `EditorSceneManager`).
- Logique testable isolée dans des classes C# simples, testées en EditMode dans `Assets/Tests/EditMode`.
