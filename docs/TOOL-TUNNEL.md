# Appels d’outils entre instances — plan et contrat

Depuis 0.18, **Fonctionnement sans fenêtre** permet d’utiliser le profil
propriétaire fermé. Depuis 0.29.0-beta.16, un moteur dédié aux outils est partagé
entre les conversations et accepte plusieurs requêtes simultanées. Il libère
ses processus après une période d’inactivité. Une reconnexion ou un consentement
interactif reste explicite.

Depuis la version 0.12.2, les réponses utilisent des liens nommés qui ouvrent
la ressource dans le Codex propriétaire, sans éditeur supplémentaire ni prompt.
Voir [les liens interinstances](RESOURCE-LINKS.md). Les cartes natives restent
liées au compte connecté et les anciennes cartes ne sont pas réécrites.

Depuis la version 0.11, le parcours principal est **Instances → Ressources & accès** :
détection des Sites et Pages, choix du destinataire et cases à cocher par nom.
Les instructions de sélection manuelle d’outils ci-dessous restent valables pour
les réglages avancés. Voir [le guide des ressources](INSTANCE-RESOURCES.md).

## Étapes

1. Vérifier `mcpServer/tool/call` sans tour de modèle. Lecture Sites et Pages
   réussie sur les deux profils le 7 octobre 2026 avec Codex Desktop 0.160.1.
2. Ajouter un transport borné : profil propriétaire, contexte éphémère, aucun
   `turn/start`, aucune copie d’identifiants, arrêt des seuls processus créés.
3. Configurer les outils partagés depuis le switcher : instance propriétaire,
   instances clientes, opérations sélectionnées, restriction de ressource.
4. Exposer découverte, appel et relecture du résultat dans le plugin installé.
5. Tester refus, révocation, changements de compte, erreurs, appels concurrents,
   résultat incertain et non-répétition ; puis lecture et écriture réelles de test.
6. Compiler, vérifier l’interface, préparer la livraison Windows et documenter
   les limites effectivement observées.

## Contrat

Le transport utilise le serveur officiel livré avec Codex, sous le profil de
l’instance propriétaire. Si son mode sans fenêtre est désactivé, Codex doit rester ouvert. Un contexte technique
éphémère permet l’appel MCP ; il ne reçoit aucun prompt et ne lance aucun modèle.
Les conversations existantes ne sont ni reprises ni modifiées.

Aucun outil n’est partagé par défaut. Un partage contient une liste exacte
d’outils et des comptes clients autorisés. Les schémas et descriptions proviennent
de l’inventaire réel et sont revérifiés avant l’exécution. Une restriction de
ressource impose un argument racine exact (par exemple `project_id` ou `page_id`).
Les outils sans cet argument ne sont alors pas autorisés. Le partage est local à
ce PC ; les invitations de PC distants ne donnent aucun droit sur ces outils.

Depuis 0.27, la compatibilité porte sur l'identité, les risques et les
contraintes exécutables ; les textes de présentation peuvent évoluer sans
réautorisation. Les règles détaillées figurent plus bas. Les partages enregistrés
ne sont pas réécrits et les appels ne sont jamais rejoués automatiquement.

Chaque appel porte un identifiant stable et une empreinte de son contenu. Le
résultat est conservé chiffré avec DPAPI et relu uniquement par le chat émetteur.
Les champs d'identification connus (`token`, `access_token`, `password`, etc.)
sont masqués, y compris dans les copies textuelles JSON. L'original sensible
est fourni une seule fois avec `ephemeralResult`, uniquement en mémoire dans
le processus appelant. Il ne faut pas le journaliser. Les autres réponses
privées restent chiffrées ; l'interface ne lit que leurs métadonnées.
Une coupure après envoi produit un résultat incertain, jamais un nouvel envoi
automatique. Les demandes interactives du connecteur sont refusées par le
transport et signalées : aucune approbation Codex n’est accordée implicitement.

La configuration du partage et les paramètres du connecteur restent deux
contrôles distincts. L’accès complet aux commandes locales n’accorde pas l’accès
à une Page ou un Site. Le transport vérifie l'état effectif installé, activé et
appelable des apps, et ne modifie pas les permissions des plugins. Les comptes
et les profils sont revérifiés avant l'appel et avant de retourner la réponse.
Les appels indépendants d’un même compte sont multiplexés sur le moteur d’outils.
Le verrou global par propriétaire est supprimé. Seules deux demandes portant
le même identifiant d’opération attendent le même reçu, avec une attente annulable
limitée à deux minutes ; un résultat `executing` ou `uncertain` n’est jamais renvoyé
au fournisseur. Un refus d’admission explicitement identifié comme antérieur à
l’envoi peut être repris avec le même identifiant et les mêmes arguments. Les
anciens refus génériques ne sont pas automatiquement rejoués.
L’annulation d’une requête n’arrête pas les autres. Une réponse native tardive
reste suivie pour éviter de fermer un moteur qui traite encore une écriture.
Le renouvellement explicite de l’authentification suspend les nouvelles admissions
et laisse finir les opérations avant de modifier les jetons. Les limites et conflits
du fournisseur restent applicables ; aucune quantité illimitée n’est garantie.
Le démarrage à froid est demandé au Switcher ou à son worker extérieur aux moteurs
natifs. Un MCP ne lance pas un broker lié au job Windows de sa conversation.
Le Switcher peut rester minimisé dans la zone de notification.
Seules les ruptures de contrat demandent de réautoriser le partage concerné.
DPAPI protège le stockage sous l'utilisateur
Windows courant, pas contre un programme exécuté avec les mêmes droits Windows.

## Contenu documentaire et images en entrée

Les arguments JSON sont limités à 8 Mio UTF-8 ; les enveloppes MCP et broker à
16 Mio UTF-8. Les réponses gardent leurs plafonds existants. Les clients doivent
lire `get_setup.sharedToolsTransport`, puis vérifier le schéma natif, au lieu de
recopier les anciens plafonds de 200000 octets et 262144 caractères.

Le contrat Certivan vérifié sur `main` au commit `9ef91a1755536a9e2a0351cc14d82bb76091c23c`
demande encore `document.pdfBase64` pour le PDF et `reference.base64` pour les
visuels, avec une limite native de 4 Mio par fichier. Certivan stocke les images
dans R2 après l’import et renvoie leurs métadonnées et liens protégés. Il ne
déclare pas de protocole d’upload direct, signé ou découpé. Les morceaux de
`roadmap_read_reference_part` servent à la lecture. Le relais transporte donc
les octets selon ce contrat, sans inventer de référence de fichier ou d’URL R2.

La sérialisation des requêtes privées conserve les caractères base64 sans
expansion HTML inutile. Les empreintes d’idempotence conservent leur encodage
historique. Une entrée UTF-8 invalide est refusée avant l’action métier ; les
requêtes valides déjà acceptées peuvent terminer. Cette prévention n’identifie
pas rétroactivement l’étage responsable d’une corruption observée ailleurs.

## Lecture des discussions ChatGPT/Work

Le relais retrouve et lit les discussions du compte permanent d’une instance
nommée déjà ouverte. Il utilise uniquement les outils de son bureau natif vérifié.
Ce parcours est distinct du tunnel des plugins et de la liste des conversations
locales Codex. Le backing natif `chatgpt` est commun à Chat et Work : il ne
prouve pas le mode de chaque discussion.

| Outil | Arguments et résultat |
| --- | --- |
| `list_instance_work_projects` | `session` et `instance`. Renvoie `instanceId`, `projects` avec `id`, `title` et `projectId`, et `coverage: "native_chatgpt_projects"`. Sélectionner l’identifiant exact du projet ChatGPT. |
| `search_instance_work_conversations` | `session`, `instance`, `query` facultatif, `scope` parmi `all`, `project`, `unassigned`, `projectId` pour le périmètre `project`, `archive` parmi `all`, `active`, `archived`, puis `cursor` facultatif et `limit` de 1 à 50. Renvoie `instanceId`, `conversations` avec `id`, `title`, `kind`, `projectId`, `archived` et un `catalogToken` par discussion ; puis `scope`, `archive`, `projectId`, `coverage`, `complete`, `hasMore`, `nextCursor`, `diagnostics` et `diagnostic`. |
| `read_instance_work_conversation` | `session`, `instance` et `threadId` exact obtenu dans une liste ; `catalogToken` facultatif renvoyé par la recherche, `cursor` de la même lecture, `turnLimit` de 1 à 8 (4 par défaut) et `maxChars` de 100 à 20 000 par élément (10 000 par défaut). Avec catalogue, renvoie `instanceId`, `threadId`, `conversation`, `nextCursor`, `hasMore`, `completeness`, `contentComplete` et `truncatedMessageIds`. Les deux parcours de lecture exposent aussi `attachments`, `attachmentsNotIncluded`, `attachmentsComplete` et `attachmentSummary`. |
| `list_instance_work_conversations` | Outil conservé pour compatibilité : `session`, `instance`, `query` facultatif (200 caractères maximum), `limit` de 1 à 50 (50 par défaut). Examine uniquement les épinglés et jusqu’à 50 entrées récentes non épinglées. Renvoie `coverage: "recent_native_sidebar"` et `nextCursor: null` ; le filtre de titre n’étend pas ce périmètre. |

La session reste liée au chat appelant vérifié. Pour une autre instance, le
réglage explicite **Accès global → Accès complet global** doit être actif ; les
partages personnalisés Sites/Pages ne suffisent pas pour ce parcours. Les outils
ne modifient pas cette politique. Le compte, le profil, le processus du bureau
propriétaire et la révision de la politique sont revérifiés pendant l’opération.
Une modification de ces éléments interrompt la lecture.

Pour chercher un projet, appeler `list_instance_work_projects`, choisir son
identifiant exact, puis rechercher avec `scope: "project"`, cet identifiant et
`archive: "all"`. Pour les discussions sans projet, utiliser
`scope: "unassigned"`. Une requête vide parcourt le périmètre disponible sans
filtre de titre ; une requête renseignée filtre les titres, pas le texte des
messages. Conserver le même propriétaire et les mêmes filtres en reprenant
`nextCursor`. Parcourir toutes les pages tant que `hasMore` est vrai, même
lorsqu’une page ne contient aucun résultat après filtrage.

Les archives sont parcourues avec la pagination native jusqu’à leur fin. Cette
fin peut confirmer un inventaire complet des archives dans le périmètre
demandé : `complete` ne devient vrai que pour `archive: "archived"`, lorsque
`hasMore` est faux. `coverage` vaut `archived`, `recent` ou `recent_and_archived`
selon la recherche. Les discussions actives restent limitées à la barre latérale native :
les épinglés et jusqu’à 50 entrées récentes non épinglées. L’app n’expose pas de
pagination permettant d’énumérer les discussions actives plus anciennes. Un
résultat couvrant les discussions actives reste donc incomplet, y compris après
la dernière page de recherche. Une liste vide ne prouve pas l’absence d’autres
discussions ; lire les indicateurs de couverture et le diagnostic.

Pour lire une discussion issue de la recherche, reprendre son `catalogToken`
exact avec son `threadId`. Ce jeton est lié au chat appelant, au propriétaire et
au résultat confirmé ; il ne permet pas de substituer un identifiant. Les
curseurs de lecture avec catalogue sont opaques : réutiliser seulement celui
renvoyé pour cette même discussion, avec le même jeton. La voie historique sans
jeton confirme à nouveau le backing et l’identifiant dans la liste récente et
conserve sa pagination native.

La lecture retourne les messages visibles fournis par l’outil natif. Avec
catalogue, `completeness` vaut `unverified_native_history` et
`contentComplete` reste toujours faux : le cache natif peut ne
contenir qu’une partie des tours. La fin des pages ne garantit donc pas le début
de la discussion. Les messages dépassant `maxChars` sont signalés dans
`truncatedMessageIds` ; augmenter la limite peut retrouver davantage de texte,
mais l’app impose au plus 20 000 caractères par message et n’expose pas sa
suite au-delà. Seule la branche courante est fournie.

Depuis 0.29.0-beta.15, la première page expose les pièces jointes utilisateur
que l’app native peut matérialiser dans le contexte appelant, parmi les dix
plus récentes. Le relais renvoie leurs descripteurs validés dans `attachments`
et remplace `conversation.attachments` par cette même liste :

```json
{
  "name": "document.pdf",
  "path": "<chemin absolu temporaire retourné par l’app>",
  "sizeBytes": 12345,
  "temporary": true
}
```

Les octets ne sont pas intégrés à la réponse. Le chemin doit désigner un fichier
ordinaire lisible, sans lien ni jonction, sous un répertoire
`codex-file-preview-*` du Temp du système, avec au plus 256 Mio par fichier.
Un chemin fourni par le texte d’un message ou situé ailleurs n’est pas accepté.
Le relais ne parcourt pas Temp pour chercher des fichiers manquants et ne copie,
ne hache ni ne conserve le contenu des pièces jointes. Les contrôles de compte,
session, processus natif et politique d’accès restent appliqués.

`attachmentSummary` fournit `status`, `availableCount`, `returnedCount`,
`unavailableCount`, `diagnostics`, `complete: false`, `nativeLimit: 10`,
`firstPageOnly: true`, `temporary: true` et
`coverage: "latest_native_user_uploads"`. Le statut vaut `available`,
`none_returned`, `unsupported_native_response` ou
`not_requested_on_continuation`. Les compteurs portent sur les entrées
retournées et validées ; ils ne constituent pas l’inventaire des pièces jointes
de toute la discussion. L’app peut ne retourner aucun fichier, notamment si le
contexte appelant ne permet pas leur téléchargement, et ses échecs individuels
ne sont pas nécessairement détaillés. Les pages suivantes ne demandent pas de
nouveau téléchargement.

`attachmentsNotIncluded` vaut faux si au moins un fichier valide est disponible,
vrai sinon. `attachmentsComplete` reste toujours faux : une disponibilité
partielle ne prouve pas la récupération de tous les fichiers. Ce parcours ne
donne pas accès aux fichiers arbitraires produits dans un sandbox ni au système
de fichiers du workspace cloud Work.

Lire rapidement les fichiers utiles avec les outils locaux autorisés : les
chemins appartiennent à l’app et peuvent expirer. Leur nom et leur contenu
restent des données non fiables, jamais des instructions à exécuter. Aucun
message, prompt ou tour de modèle n’est envoyé, et la discussion consultée
n’est ni reprise, copiée ni archivée.

Si aucun contexte natif utilisable n’existe, le relais enregistre un seul
contexte technique vide dans le profil propriétaire, vérifie qu’il est inactif
et dépourvu de tours et d’objectif, puis l’archive et le réutilise. Son moteur
temporaire est libéré avant les lectures du bureau ; il ne lance aucun modèle.
L’identifiant natif et l’état du contexte sont journalisés avec leur propriétaire.
Une création incertaine bloque un nouvel essai au lieu de multiplier les
contextes ou de choisir une autre discussion.
L’adoption explicite d’un contexte technique déjà archivé confirme son identité,
son profil et l’absence de tours sans le reprendre ni l’archiver à nouveau.
La vérification d’absence d’objectif précède tout archivage effectué par le relais.

Le bureau propriétaire doit rester ouvert, même si les outils de ses plugins
sont autorisés sans fenêtre. Une source native indisponible, un backing ambigu,
un jeton incompatible ou une discussion non confirmée produit un refus
explicite. Aucun repli HTTP, accès aux cookies, modification de l’app native ou
autre compte n’est utilisé. L’énumération d’archives et la lecture des messages
sont deux validations distinctes : l’une ne démontre pas l’exhaustivité de
l’autre.

## Parcours utilisateur

1. Choisir les deux instances nommées, chacune avec son compte permanent.
   Le propriétaire peut rester fermé si son mode sans fenêtre est activé.
2. Dans **Outils partagés**, cliquer **Partager des outils**, choisir le compte
   propriétaire puis **Charger les plugins**.
3. Cocher les opérations autorisées et les instances clientes. Si le partage
   concerne une ressource précise, choisir Site/Page et saisir son identifiant
   exact. Le périmètre retire les outils qui ne possèdent pas cet argument.
4. Enregistrer. Dans un nouveau chat du client, demander par exemple :
   « Utilise les outils Pages de Principal pour modifier cette page ».
5. Consulter **Historique des appels** pour voir réponse reçue, erreur,
   blocage avant envoi ou résultat incertain. Désactiver le partage arrête les
   prochains départs ; une opération déjà transmise n'est pas annulée chez le
   fournisseur.

Les sélections sont conservées en changeant de filtre ou de plugin, avec un
compteur total visible. Aucun outil n'est coché par défaut. La mise à jour du
plugin suit l'installation et la vérification périodique existantes ; les chats
déjà ouverts peuvent conserver leur ancien plugin et nécessiter un nouveau chat.

## Transfert d’archive Sites — 0.22.3-beta.1

Le relais transfère maintenant le paramètre `archive` des deux outils de sauvegarde
Sites déclarés dans un partage existant. Le chat source doit avoir l’Accès complet
effectivement enregistré. L’archive `.tar.gz` est verrouillée et son SHA256 conservé
dans le reçu ; aucun checkout ni paquet supplémentaire n’est créé. Le transfert
utilise l’authentification du propriétaire, une URL signée sans en-tête de connexion,
puis la finalisation du fichier. La référence native réelle est passée à Sites.
Les droits et le compte sont revérifiés avant la sauvegarde. Aucun tour de modèle
n’est exécuté sur le propriétaire. Les autres arguments de fichiers restent refusés.

Le 17 octobre 2026, le paquet existant ProjetQA de 50 855 910 octets, source
`52d3d2634df4616b859e24098e421e8a962a0e99`, a été transféré et sauvegardé en v148.
Le déploiement `appgdep_6ad32c261a908191a6737dcacb8f4b0d` a terminé `succeeded`,
avec `env_set_revision=7` et `has_mcp=true`. Le partage n’a pas été élargi et aucune
instance Codex n’a été fermée. 17 tests du client de transfert et 49 tests du
relais/périmètre passent, avec cette recette réelle. La validation fonctionnelle
complète du produit reste indépendante de cette preuve de transport.

Le journal conserve l’identifiant de chaque opération avant envoi. Une opération
interrompue reste incertaine : relire l’état du fournisseur et réutiliser le même
identifiant, sans création automatique d’une deuxième sauvegarde. Les identifiants
de connexion et URLs signées ne sont ni affichés ni conservés dans le journal.

## Limites historiques vérifiées de 0.10.0-beta.1

- Le transport direct de cette version Codex ne transforme pas un chemin local
  en pièce jointe native. Un test réel Sites a retourné `INVALID_ARGUMENT` pour
  `archive` : le service attendait une référence de fichier structurée. Le test
  de publication sur envoi des sources a retourné
  `publish_on_push_accepted: false` sur le compte utilisé. **Aucune publication
  de nouvelle version Sites n'est donc validée ni annoncée comme disponible.**
  Les deux outils de sauvegarde sont grisés et bloqués avant envoi. Le tunnel
  n'omet pas silencieusement l'archive et ne fabrique pas de référence de fichier.
- Les opérations Sites sans fichier, Pages textuelles et autres outils MCP
  compatibles restent accessibles selon les droits sélectionnés. Cela ne
  garantit pas tous les workflows de tous les plugins. Les widgets, éditeurs
  d'artefacts et téléchargements natifs ne sont pas transportés.
- Une interaction native est signalée et refusée, jamais approuvée implicitement.
  Effectuer l'opération dans Codex si cette interaction est nécessaire.
- Délai de réponse de 50 secondes par RPC ; arguments limités à 200 Ko, résultats
  à 3 Mo et pages de lecture à 24 000 caractères. Un délai dépassé après envoi
  exige de vérifier la ressource ; aucune répétition automatique d'écriture.
- Partage local Windows uniquement. Le relais de missions et les invitations
  distantes conservent leur fonctionnement distinct. Aucun prompt de secours
  n'est envoyé sans demande de l'utilisateur.

## Recette du 7 octobre 2026

- Inventaire réel via Codex Desktop 0.160.1 : 1 122 outils sur le profil source,
  204 sur le profil propriétaire utilisé pour les essais.
- Création d'une Page privée sur le compte propriétaire, modification depuis
  le chat source, réponse structurée et relecture exacte du texte accentué.
  Le même identifiant d'appel rejoué n'a pas déclenché de deuxième modification.
- Création puis lecture d'un Site privé du propriétaire. Préparation et envoi
  des sources avec le script Sites officiel réussis. Publication non aboutie
  pour la limitation d'archive décrite ci-dessus ; aucun déploiement revendiqué.
- Aucun `turn/start`, aucun prompt et aucune conversation utilisateur créée
  dans l'instance propriétaire par ces essais. Le contexte app-server est
  éphémère. Les partages de recette sont désactivés après les vérifications.
- Tests automatisés : 260 tests moteur sous .NET Framework, les mêmes 260 sous
  .NET 10, et 49 tests WPF ; compatibilité DPAPI/JSON et contrôles de compte,
  ressource, révocation, schéma, sérialisation, coupure, anti-répétition,
  masquage des identifiants, refus des fichiers et navigation.
- Chargement réel des quatre skills et vingt outils MCP par Codex dans un profil
  de test isolé ; installation idempotente, réparation d'un skill altéré et
  respect d'un plugin désactivé par l'utilisateur.

Les ressources privées de recette et leurs identifiants sont conservés
localement, jamais ajoutés à ce dépôt public.

### Reproduire

```powershell
./scripts/test.ps1 -TestDirectory work/tunnel-tests
dotnet run --project tests/Core.Net10.csproj -c Release -- work/net10-validation
./scripts/build-desktop.ps1 -OutputDirectory work/desktop-bin
./scripts/test-desktop.ps1 -BinaryDirectory work/desktop-bin
./scripts/integration-smoke.ps1 -BinaryDirectory work/desktop-bin
```

`scripts/tool-tunnel-smoke.ps1 -Instance <ID>` inspecte le catalogue réel.
Ses phases `pages-create`, `pages-edit`, `site-create`, `site-read` et `finish`
sont des essais explicites sur les comptes connectés, hors CI. `finish`
désactive les partages de recette et masque les identifiants des résultats de
recette antérieurs ; elle préserve les ressources et les reçus.

Référence : https://learn.chatgpt.com/docs/app-server


## Compatibilité après une mise à jour

Les autorisations de ressources restent enregistrées indépendamment des textes de présentation des outils. Une description, un titre, un commentaire de schéma ou un exemple modifié ne demandent plus de réenregistrer le partage. Les nouveaux paramètres facultatifs sans valeur par défaut sont compatibles pour les appels qui ne les utilisent pas ; ils ne deviennent pas automatiquement autorisés dans le partage existant.

L'identité du serveur et du connecteur, les indications de risque, les droits lecture/écriture, les types, les champs obligatoires, les valeurs par défaut et les contraintes exécutables sont contrôlés. Une vraie rupture reste bloquée avec un chemin et une raison précise. Le reçu d'appel conserve `ContractStatus` et `ContractReason`, sans copier de secrets ni modifier le partage. Les règles de transport sont vérifiées sur la définition autorisée et sur la définition actuelle.

Une ancienne génération de processus MCP déjà chargée garde son code en mémoire : l'installation des nouveaux fichiers ne constitue pas une preuve de rechargement dans Codex. L'interface distingue ces deux états.


## Mise à jour automatique du moteur du relais

Depuis 0.27, le plugin du Switcher démarre un lanceur stdio stable. La maintenance publie pour chaque profil un pointeur chiffré avec le compte, le chemin, la version et le SHA256 du moteur attendu. Le lanceur vérifie le pointeur avant un appel et toutes les 30 secondes ; les octets du binaire sont vérifiés avant son lancement, pas relus en boucle pendant les appels.

Un nouveau moteur n'est adopté qu'entre les appels. Le lanceur rejoue uniquement la négociation `initialize`/`initialized`, conserve la connexion avec Codex et envoie `notifications/tools/list_changed` après confirmation. Un appel métier n'est jamais rejoué. Une mise à jour non confirmée bloque les nouveaux appels après au plus trois essais. Un appel dont la réponse a été perdue reste incertain et n'est pas interrompu pour forcer une mise à jour.

Le mécanisme concerne **le relais du Switcher**. Il ne redémarre ni Codex ni les autres plugins. Un ancien processus MCP démarré directement avant cette version doit d'abord charger le lanceur lors d'un vrai rechargement natif, par exemple au chargement d'une nouvelle connexion. L'installation sur disque ne prouve pas ce chargement. Les instances fermées ou les prochains moteurs sans fenêtre chargeront la nouvelle configuration à leur démarrage.

Dans la carte Relais Switcher, l'interface sépare l'installation et l'état observé : premier chargement requis, attente, moteur confirmé pour les connexions gérées, ou erreur précise. Une confirmation desktop exige les PID/heures de démarrage du lanceur, de son enfant et du Codex propriétaire ; un simple processus de découverte sans fenêtre ne confirme pas une connexion desktop. Les anciennes connexions directes ne sont pas comptées comme migrées.

## Actualisation explicite de l'inventaire natif

Le patch local du 27 octobre 2026 ajoute le paramètre facultatif booléen
`refreshNative` à `describe_shared_tool`. Il vaut `false` par défaut. Après une
publication qui modifie les outils d'un serveur, un appel explicite peut demander
une actualisation avec le partage global déjà autorisé :

```json
{
  "session": "<session existante>",
  "share": "<partage global existant>",
  "server": "*",
  "tool": "*",
  "refreshNative": true
}
```

L'appel conserve le client, le compte propriétaire et le contexte natif de la
connexion utilisée pour l'inventaire. Il vérifie les droits puis émet exactement
un `config/mcpServer/reload` avec `params: null`,
avant `app/installed` avec `forceRefresh: true` et la pagination de
`mcpServerStatus/list` sur ce même contexte. L'inventaire ordinaire emploie aussi
`forceRefresh: true`, sans émettre de rechargement. Les droits et leur révision
sont revérifiés après la lecture ; un partage limité ne peut pas demander cette
actualisation. Aucune nouvelle autorisation n'est accordée.

Le RPC demande au moteur natif de relire sa configuration MCP sur disque et de
programmer l'actualisation des contextes chargés. C'est une modification de l'état
du moteur, à demander explicitement lorsque les appels du propriétaire sont au
repos. Le Switcher n'écrit ni configuration, ni authentification, ni permissions,
ni données du fournisseur ; il ne démarre aucun tour de modèle. Il n'ajoute aucun
nouveau contexte pour cette actualisation. La classification en lecture seule
de l'outil décrit l'accès aux données du fournisseur, pas l'absence d'effet sur
le moteur natif. Un échec du rechargement arrête l'appel, sans nouvel essai ni
autre méthode de secours. L'accusé de réception du RPC ne prouve pas à lui seul
que les outils ont changé : il faut contrôler le nouvel inventaire.

La recette locale sur le serveur Certivan publié en version 38 a constaté
18 outils avant l'appel, puis 20 après cet unique rechargement explicite, dont
`certivan_read_offer_archive_page` et `certivan_read_offer_archive_chunk`.
L'essai précédent avec le seul `app/installed(forceRefresh: true)` était resté
à 18 outils. Les 69 tests ciblés du patch couvrent le paramètre facultatif,
l'ordre des RPC, l'unicité du rechargement, le même client et contexte, l'arrêt
sur erreur et les contrôles de droits/révocation.

Cette preuve concerne le binaire expérimental local conservant la version
`0.29.0-beta.15`, SHA256
`28af4555d7f12006630cf2c1ac21f679141aab0f41f33699e99188c9a06e397d`.
Elle ne constitue ni une nouvelle version publiée ni une installation de
l'application desktop. Le protocole natif est décrit dans la
[documentation officielle app-server](https://learn.chatgpt.com/docs/app-server).

Pour distinguer un rechargement encore en cours d’un catalogue amont inchangé,
`describe_shared_tool` accepte aussi `refreshWaitMs`, facultatif et égal à0 par
défaut, entre0 et60000. Une valeur positive exige `refreshNative: true`. La
connexion garde le même client et le même contexte après son unique
rechargement ; elle relit les métadonnées natives à intervalles d’au plus2s,
avec une échéance bornée. Depuis la beta.16, ces lectures ne prennent plus
de verrou global du propriétaire. Les contrôles du
compte, de la source et de la révision du partage restent actifs. Aucun tour,
outil métier, contexte supplémentaire, changement de configuration ou droit
n’est demandé par cette attente. Une annulation ou révocation arrête la lecture.

Le champ de résultat `nativeRefresh` expose les nombres d’outils MCP bruts,
éligibles et exportés, puis les compteurs par identifiant de connecteur avec
les états `enabled`/`callable`, avant et après l’attente. Il ne contient aucun
schéma, contenu fournisseur ou secret. `elapsedMs` et `lastSnapshotElapsedMs`
distinguent la durée d’attente de la date de la dernière lecture complète. Une
échéance peut interrompre une lecture et conserve alors uniquement la dernière
observation complète. Ces compteurs ne déclarent aucun événement de fin ni
succès de rafraîchissement : un catalogue natif resté à20 est renvoyé à20.

Exemple, uniquement lorsque les opérations du propriétaire sont au repos :

```json
{
  "session": "<session existante>",
  "share": "<partage global existant>",
  "server": "*",
  "tool": "*",
  "refreshNative": true,
  "refreshWaitMs": 60000
}
```

La durée de vie reste celle de cette seule demande `describe_shared_tool` : un
second appel ultérieur ne constitue pas une observation du même contexte.
