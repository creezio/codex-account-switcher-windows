# 0.29.0-beta.14 — catalogue natif des discussions ChatGPT/Work

Le relais ajoute `list_instance_work_projects` et
`search_instance_work_conversations` pour retrouver les discussions d’une
instance nommée, par titre, projet ou absence de projet. La recherche parcourt
les archives avec leur pagination native et permet de lire un résultat grâce
à son jeton de catalogue. L’ancienne liste des discussions récentes est
conservée pour compatibilité.

Le bureau propriétaire doit rester ouvert. La lecture entre instances exige
le réglage explicite d’accès complet global déjà en place. Le compte permanent,
la session appelante, le profil, le processus natif et la politique d’accès
restent vérifiés. Aucun message ni tour de modèle n’est envoyé ; aucun compte,
cookie ou accès HTTP de secours n’est utilisé.

## Couverture du catalogue

Les archives peuvent être parcourues jusqu’à leur fin, y compris lorsqu’une
page intermédiaire est vide après filtrage. Cette fin concerne seulement les
archives du périmètre demandé. Les discussions actives restent limitées aux
épinglés et aux 50 entrées récentes non épinglées exposées par l’app native.
Une discussion active ancienne peut donc manquer, même après la dernière page.
La recherche filtre les titres ; elle ne recherche pas dans les messages.
Le backing ChatGPT est commun aux modes Chat et Work.

## Limites de lecture

Les résultats avec catalogue utilisent des jetons et curseurs liés au chat
appelant et à la discussion confirmée. Le relais signale les messages tronqués
et indique toujours `contentComplete: false` : le cache natif peut être partiel,
et la fin de ses pages ne prouve pas que le début de l’historique a été lu.

L’app native limite chaque message à 20 000 caractères sans accès à sa suite,
fournit la branche courante et n’inclut pas le contenu des fichiers et images
joints. Cette version améliore la recherche et rend ces limites visibles ; elle
ne promet pas l’accès à toutes les discussions anciennes ni à tout leur contenu.

## Validation et livraison

59 tests ciblés réussissent sous .NET Framework et sous .NET 10, ainsi que
107 tests de contrat existants. Les nouveaux cas couvrent la pagination native,
les discussions archivées hors liste récente, les filtres de projet, les jetons,
la révocation d’accès, les cycles et les indications de contenu incomplet.

La recette sur Syntonomy compare le catalogue MCP à un inventaire natif séparé :
24 discussions exposées dans « Certivan Marketplace », toutes lues sans erreur,
et 5 discussions hors projet, avec une lecture contrôlée. Les 25 pages de lecture
renvoient 52 éléments visibles, sans message signalé tronqué pendant cette recette.
Le catalogue natif d’archives est vide : les anciennes archives sont couvertes
par les tests synthétiques, sans prétendre à une vérification réelle sur ce compte.
La preuve est conservée dans `work/certivan-native-history-acceptance.json`, sans
corps de message ni jeton d’accès.

La compilation portable réutilise 468 fichiers du runtime existant. Le relais de
la conversation appelante est activé en 0.29.0-beta.14 ; `get_setup` confirme
les nouveaux outils et leurs limites de couverture. Les instances ouvertes n’ont
pas été redémarrées. Les exécutables de recette ont été retirés. Une étape
supplémentaire combinant un test du serveur MCP par processus et le retrait de
la compilation précédente a été refusée par le contrôle automatique avec le
motif « blocked by policy » ; la compilation 0.29.0-beta.13 est conservée.
Aucune publication GitHub n’est effectuée.
