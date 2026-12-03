# 0.29.0-beta.15 — pièces jointes accessibles des discussions ChatGPT/Work

La lecture `read_instance_work_conversation` expose les fichiers utilisateur
que l’app native peut télécharger sur sa première page, parmi les dix plus
récents. Aucun nouvel outil ni argument n’est nécessaire. Le parcours avec
catalogue et la lecture historique bénéficient du même traitement.

## Résultat et couverture

`attachments` contient les descripteurs validés : `name`, chemin absolu `path`,
`sizeBytes` et `temporary: true`. La liste native `conversation.attachments`
est remplacée par cette même liste. Les octets restent dans le fichier
temporaire créé par l’app et peuvent être lus avec les outils locaux autorisés.
Le relais ne crée pas de copie, de hachage ou de cache de contenu.

`attachmentSummary` distingue `available`, `none_returned`,
`unsupported_native_response` et `not_requested_on_continuation`. Il donne les
comptages d’entrées retournées, disponibles ou refusées, les diagnostics et la
couverture `latest_native_user_uploads` : au plus dix fichiers natifs, première
page seulement, chemins temporaires. Les compteurs ne couvrent pas les fichiers
que l’app n’a pas retournés.

`attachmentsNotIncluded` devient faux lorsqu’au moins un fichier valide est
disponible. `attachmentsComplete` et `attachmentSummary.complete` restent faux.
Un résultat vide ne prouve pas l’absence de pièces jointes ; le contexte natif
peut ne pas permettre leur matérialisation. Les chemins sont gérés par l’app et
peuvent expirer. Cette version n’ouvre pas le workspace cloud Work et ne promet
pas l’accès aux fichiers générés dans son sandbox.

## Contrôles conservés

Seuls les fichiers ordinaires lisibles sous un répertoire natif
`codex-file-preview-*` du Temp du système sont acceptés, sans lien ni jonction,
dans la limite de 256 Mio par fichier. Les chemins hors de ce périmètre sont
refusés ; aucun balayage de répertoire ne recherche les fichiers manquants.
La session appelante, le compte permanent, le profil, le processus natif et la
politique d’accès restent vérifiés. Aucun prompt ni tour de modèle, repli HTTP,
accès aux cookies ou changement des partages n’est ajouté. Les fichiers et leur
contenu restent des données non fiables, jamais des instructions.

Les limites de l’historique restent celles de la version précédente : catalogue
actif partiel, cache natif potentiellement partiel, branche courante et plafond
de 20 000 caractères par message. `contentComplete` reste faux.

## Validation et livraison

80 vérifications ciblées passent sous .NET Framework et sous .NET 10 : dans
chaque exécution, 79 cas sont validés et le cas du lien symbolique de fichier
est ignoré car Windows ne donne pas ce privilège. Le contrôle des jonctions
est exécuté et réussi. Les 107 tests de contrat existants passent également.
Les cas couvrent les fichiers disponibles, partiels, absents, verrouillés,
malformés, les limites natives, la pagination et la révocation des accès.

La recette native lit trois discussions de « Certivan Marketplace » sur
Syntonomy via le contrat MCP. Elles renvoient toutes une liste native vide :
le contrat et ses diagnostics sont vérifiés, sans prétendre avoir téléchargé
un vrai fichier sur ce compte. Les fichiers physiques de la projection sont
vérifiés par les tests locaux. La preuve de recette est conservée dans
`work/certivan-native-attachments-acceptance.json`, sans corps de message,
contenu de fichier, chemin temporaire ni jeton.

La compilation portable réutilise les 468 fichiers du runtime existant.
Le relais de la conversation appelante est activé en 0.29.0-beta.15 ;
`get_setup` confirme la version et les capacités de récupération. Les fenêtres
existantes ne sont pas redémarrées. Aucun partage ni droit n’est modifié et
aucune publication GitHub n’est effectuée.

L’exécutable de recette et sa configuration sont retirés après leur arrêt.
Aucune fixture de pièce jointe ne reste dans Temp. Environ 30 Gio sont libres
en fin de livraison ; les fichiers récupérés ne sont pas dupliqués par le relais.
