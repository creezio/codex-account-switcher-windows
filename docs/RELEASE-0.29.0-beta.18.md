# 0.29.0-beta.18 — Initialisation du bootstrap MCP

Les nouveaux chats de la vague Certivan ont reçu un catalogue en cache, puis
le client natif a retiré Creezio faute de connexion MCP prête. Les journaux
montrent des initialisations expirées à 30 secondes. La machine était également
saturée en mémoire ; arrêter les seules installations de la vague a permis
aux clients stdio officiels de reprendre. Cette reprise du transport ne prouve
pas le rétablissement de la surface d’outils du modèle.

Les observations de diagnostic du bootstrap ne retardent plus son initialisation.
Elles sont publiées par un seul reporter et regroupées lorsque plusieurs états
se suivent. Les contrôles de compte, de cible, de version, d’empreinte et le
handshake restent synchrones ; aucune permission n’est modifiée.

Le nouveau parent est publié sous `bootstrap/multiplex-v2` : le parent v1 déjà
chargé n’est pas réécrit. Une reconnexion native est nécessaire pour charger
ce nouveau parent. Un client qui valide le chemin du bootstrap doit accepter
ce protocole officiel à partir de la beta.18, en lisant sa configuration courante.

Le multiplexer lit aussi les grandes requêtes avec le plafond dédié de 16 Mio,
et conserve les limites d’arguments à 8 Mio. Le test de régression transporte
un PDF fictif de 4 Mio en base64, avec une seule émission et une réponse corrélée.

La reprise métier doit être confirmée dans chaque chat existant par un
`get_setup` natif, puis une lecture des schémas et des réservations courantes.
Un binding réussi ou une réponse du helper seuls ne permettent pas de déclarer
la surface native rétablie. Aucune mutation incertaine ne doit être rejouée.
