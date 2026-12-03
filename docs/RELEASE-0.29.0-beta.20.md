# 0.29.0-beta.20 — Reprise explicite avant envoi métier

`resume_shared_tool` reprend un appel du même chat sous son identifiant original.
Le reçu doit être bloqué, sans résultat ni envoi métier possible. L’appelant
fournit les mêmes partage, serveur, outil et arguments, ainsi que `expectedUpdated`
copié exactement depuis le reçu courant et `explicitResume: true`.

Le verrou par identifiant est partagé avec `call_shared_tool`. Une seule reprise
peut franchir la même révision ; les concurrents relisent le reçu. Les contrôles
de source, compte, propriétaire, révision du partage, ressource et contrat natif
sont réexécutés avant l’envoi. Les arguments ne sont pas enregistrés par la reprise.
La date de création est conservée ; le compteur est borné à 1000 et l’historique
aux huit derniers horodatages.

Le journal inscrit la possibilité d’un envoi métier avant l’appel du fournisseur.
Un état `executing`, `uncertain`, `completed` ou `tool_error` n’est jamais repris.
Les refus connus d’approbation, d’identité, d’authentification, de permission ou
de contrat restent exclus. Le moteur conserve son comportement de refus des
interactions qu’il ne peut pas présenter à l’utilisateur.

Les anciens reçus beta.19 sont admis seulement pour les formes exactes des deux
erreurs de prévol `rpc--32603` et `timeout`, sans résultat ni trace d’envoi ou de
contrat. Ils restent conservés sous le même ID. Un simple replay ordinaire ne
réactive pas ces reçus ; l’action explicite est requise.

Le broker transporte désormais méthode, code, catégorie et indicateur d’envoi RPC
expurgés. Le message et les détails natifs ne sont pas exportés. Une erreur
`-32603` générique reste de catégorie inconnue. Les résultats sensibles restent
accessibles une seule fois via `ephemeralResult`, puis expurgés du stockage.

## Protocole de reprise pour le chat propriétaire

1. Lire `read_shared_tool_result` avec son propre binding et l’ancien ID.
2. Exiger `call.resumeEligible: true` et conserver `call.updated` sans le normaliser.
3. Appeler `resume_shared_tool` avec les huit champs obligatoires :
   `session`, `id`, `share`, `server`, `tool`, `arguments`, `expectedUpdated`,
   `explicitResume: true`. Ne générer ni nouvel ID, ni requestId, ni clé.
4. Traiter le résultat et une éventuelle valeur sensible dans la mémoire de ce
   même chat, puis relire le résultat paginé et vérifier l’effet métier courant.
   Un reçu terminé ne prouve pas, à lui seul, que le fournisseur a accepté l’action.

Une révision périmée, un changement de droits ou une erreur d’inventaire impose
une nouvelle lecture du reçu. Cela n’autorise jamais une seconde écriture après
un résultat incertain ou un envoi déjà possible. Les appels indépendants restent
concurrents ; seule une même opération est sérialisée.
