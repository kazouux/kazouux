# 0 € de frais supplémentaires — réglages à contrôler

Le Workshop utilise uniquement les quotas inclus dans vos quatre abonnements : ChatGPT pour le Lead, et trois abonnements Claude pour les agents. Ce guide indique ce que le Workshop vérifie lui-même, ce qu'il ne peut pas vérifier, et les réglages à contrôler vous-même.

> Les libellés des menus changent régulièrement chez OpenAI et Anthropic. Si un intitulé ne correspond plus, cherchez la section « Usage », « Facturation » ou « Crédits » de votre compte.

## Ce que le Workshop vérifie lui-même

| Point | Comment | Si ce n'est pas bon |
|---|---|---|
| Aucune clé API transmise aux agents | Il retire toutes les variables `ANTHROPIC_*`, `CLAUDE_*` et Bedrock/Vertex de l'environnement de chaque agent. Il signale celles qui sont définies sur le PC | Variables retirées de l'environnement de l'agent, avertissement affiché |
| Aucun réglage ne fournit de clé | Il cherche `apiKeyHelper`, `primaryApiKey`, `env.ANTHROPIC_*`, `forceLoginMethod: console`… dans les réglages du profil, du projet et de la machine. Seuls les noms sont lus, jamais les valeurs | Automatisation **refusée** |
| Connexion par abonnement | Commande officielle `claude auth status --json` : la méthode doit être une connexion claude.ai et le fournisseur `firstParty` | Clé API ou Console : **refusé**. Mode inconnu : **non vérifié**, relais manuel |
| Un abonnement distinct par agent | Chaque agent a son propre `CLAUDE_CONFIG_DIR`. Le Workshop vérifie que la CLI l'utilise et que deux agents ne partagent pas le même dossier | **Refusé** |
| Bon compte | Si vous indiquez le compte attendu et que la CLI communique l'adresse, elles doivent correspondre | **Refusé** (aucun autre compte n'est utilisé à sa place) |
| Avant chaque mission | Toutes ces vérifications sont relancées juste avant chaque lancement | La mission passe en relais manuel |
| Pendant la mission | Un message « crédits insuffisants », « clé API invalide » ou « usage supplémentaire » sur la sortie d'erreur coupe l'automatisation de cet agent | Mission en relais manuel, confirmation de facturation annulée |
| Quota épuisé | Message de limite d'usage → statut « En attente de quota » ; heure de réinitialisation affichée **seulement** si Claude la communique | Pause, aucune bascule vers un autre compte ou un autre mode |

Le Workshop n'appelle **aucune API OpenAI ni Anthropic** directement : il n'a aucune clé et n'en demande aucune.

## Ce que le Workshop ne peut pas vérifier : à contrôler vous-même

### Pour chacun des trois comptes Claude

1. Connectez-vous sur claude.ai **avec ce compte**.
2. Dans **Paramètres → Utilisation** (ou « Usage »), **désactivez l'usage supplémentaire** (« extra usage ») et tout rechargement automatique associé. Une fois activé, l'usage supplémentaire facture le dépassement du quota inclus : c'est le principal risque de frais.
3. Vérifiez qu'aucun crédit prépayé n'est rechargé automatiquement.
4. N'utilisez pas la Console Anthropic (console.anthropic.com) pour ces agents : elle facture à l'usage.
5. Dans le Workshop, cochez « J'ai vérifié que l'usage supplémentaire payant est désactivé sur ce compte Claude », puis cliquez sur **Vérifier**.

Tant que cette case n'est pas cochée, l'automatisation de l'agent reste **désactivée** : vous utilisez le relais manuel. La case est décochée automatiquement si le dossier du profil change ou si un signal de facturation apparaît.

Contrôle en ligne de commande, pour un profil :

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:LOCALAPPDATA\UnityWorkshop\claude-profiles\gameplay"
claude auth status --text
```

### Pour ChatGPT (Lead)

- Le Lead est votre conversation ChatGPT habituelle, incluse dans votre abonnement. Le Workshop ne s'y connecte pas : vous copiez et collez.
- Dans les réglages du compte (section facturation ou crédits), vérifiez qu'aucun **achat ou rechargement automatique de crédits** n'est activé.
- N'utilisez pas la plateforme API d'OpenAI (platform.openai.com) pour ce flux : elle est facturée à l'usage.

### Sur le PC

- Aucune variable `ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN` ou `CLAUDE_CODE_OAUTH_TOKEN` ne devrait être définie. Le Workshop les retire de toute façon pour les agents. Vérification : `Get-ChildItem Env: | Where-Object Name -like 'ANTHROPIC_*'`.
- Ne passez jamais `--bare` à Claude Code (ce mode n'accepte qu'une clé API). Le Workshop ne l'utilise pas.

## Conditions d'utilisation

Le Workshop utilise uniquement les commandes officielles de Claude Code (`claude auth login --claudeai`, `claude auth status`, `claude -p`). Il ne récupère aucun cookie ni jeton de session et ne contourne aucune limite. L'usage de plusieurs abonnements personnels doit rester conforme aux conditions d'utilisation d'Anthropic et d'OpenAI en vigueur : vérifiez-les pour votre situation.
