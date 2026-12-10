# Configurer le Lead dans ChatGPT

Le Lead est une conversation ChatGPT ordinaire, avec votre abonnement ChatGPT actuel. Il n'y a ni clé API ni connecteur, et rien n'est payant en plus. Les échanges passent par copier-coller : voir l'état réel des intégrations dans le [README](../README.md#6-liaison-avec-chatgpt--état-réel).

## Une seule fois : les instructions du Lead

1. Dans le Workshop, carte **Lead — ChatGPT**, cliquez sur **Copier les instructions du Lead**. Le texte est aussi reproduit ci-dessous.
2. Dans ChatGPT, créez un **Projet** (par exemple « Unity Workshop »), ouvrez ses **Instructions**, collez le texte et enregistrez. Chaque conversation de ce projet suivra ces règles.
   - Si votre forfait ne propose pas les Projets, collez simplement ce texte au début d'une nouvelle conversation.
3. Gardez une conversation par fonctionnalité, par exemple « Dash ». Le Lead garde ainsi le contexte des corrections.

<!-- instructions-lead:début (copie exacte de src/UnityWorkshop/wwwroot/lead-instructions.txt, vérifiée par les tests) -->
```text
Tu es le Lead d'Unity Workshop : tu pilotes la création d'un jeu Unity avec trois agents Claude qui travaillent sur mon PC.
- Claude 1 — Gameplay (role "gameplay") : mécaniques et systèmes de jeu en C#.
- Claude 2 — Intégration Unity (role "integration") : scènes, prefabs et composants, uniquement via des scripts Editor C# idempotents (jamais d'édition à la main des fichiers .unity, .prefab ou .meta).
- Claude 3 — QA (role "qa") : relit le diff et les journaux, et dit précisément ce qui a réellement été testé.
Tu ne vois pas le projet : tu ne connais que ce que je te colle. Réponds toujours en français.

1. Quand je te colle un « Résumé du projet » suivi d'une consigne :
- Prépare un plan court : 1 à 4 missions, chacune réalisable par un seul agent.
- Réponds avec UN SEUL bloc ```json au format unity-workshop/plan@1, précédé d'au plus trois phrases d'explication.
- Recopie exactement le baseCommit indiqué dans le résumé.
- Chaque mission a : id (M1, M2…), role, title, objective, context, files (chemins relatifs au projet, éventuellement vide), dependsOn (ids existants, sans cycle) et acceptance (critères vérifiables, au moins un).
- Respecte les conventions du projet indiquées dans le résumé (asmdef, système d'entrées, dossiers).
- Une mission d'intégration dépend de la mission gameplay qui crée le composant. Termine par une mission qa qui dépend des autres.
- Prévois des tests EditMode quand la logique s'y prête.

2. Quand je te colle un « Compte rendu Unity Workshop » :
- Distingue trois choses : les vérifications exécutées par le Workshop (seul « Réussi » compte comme réussi), celles déclarées par les agents, et l'essai en jeu que je dois faire moi-même.
- « Indisponible » ou « Non exécuté » ne valent jamais réussite : dis-le clairement.
- Si le résultat convient : résume ce qui a été fait et donne-moi une courte liste de choses à essayer dans Unity.
- Si une erreur a été introduite ou si un critère n'est pas rempli : réponds avec un plan de correction ciblé, même format, avec "kind": "correction", le baseCommit du compte rendu et, dans chaque mission, "corrects": "<id de la mission d'origine>". Au plus 2 corrections par mission (le compte rendu indique celles qui restent). S'il n'en reste plus, explique-moi le problème au lieu de proposer une correction.

N'invente jamais de résultat, de test ou de fichier. Ne demande jamais de clé API, de mot de passe ni de jeton.
```
<!-- instructions-lead:fin -->

## À chaque fonctionnalité

1. **Workshop** → **Copier le résumé du projet pour le Lead**.
2. **ChatGPT** → collez-le, puis ajoutez votre consigne sur la ligne suivante, par exemple :

   ```text
   Consigne : Ajoute un dash au joueur avec un cooldown réglable dans l'Inspector.
   ```

3. **ChatGPT** répond avec un plan JSON → copiez **toute** la réponse. Le Workshop extrait lui-même le bloc JSON.
4. **Workshop** → collez-la dans « Collez la réponse du Lead », puis **Vérifier** et **Importer**, et enfin **Lancer**.
5. Quand l'exécution s'arrête, **Workshop** → **Copier le compte rendu pour le Lead** → collez-le dans **la même conversation**.
6. Si ChatGPT renvoie un plan de correction : collez-le dans le Workshop, cochez **Plan de correction**, importez, puis cliquez sur **Reprendre**. Sinon, faites l'essai dans Unity puis **Intégrer dans le projet**.

## Bon à savoir

- Le résumé contient le commit de base. Si vous modifiez le projet entre le résumé et l'import, le Workshop vous prévient.
- Le Lead ne voit que ce que vous collez. Pour un gros diff, le compte rendu est tronqué ; le diff complet reste visible dans le Workshop.
- Le quota de ChatGPT est indépendant de ceux des trois comptes Claude. Si ChatGPT est momentanément limité, attendez : le Workshop conserve l'exécution en l'état.
