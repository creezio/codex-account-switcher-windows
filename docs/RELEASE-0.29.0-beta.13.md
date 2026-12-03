# 0.29.0-beta.13 — lecture des discussions ChatGPT/Work

Cette livraison locale ajoute deux outils au relais :
`list_instance_work_conversations` retrouve les titres récents d’une instance
nommée, puis `read_instance_work_conversation` lit les messages visibles et leur
pagination native. Le bureau propriétaire doit être ouvert. Une lecture entre
instances exige le réglage explicite d’accès complet global déjà en place.

La lecture conserve le compte permanent de chaque instance et revérifie la
session appelante, le profil, le processus natif et la politique d’accès pendant
l’opération. Elle n’envoie aucun message et ne lance aucun tour de modèle.
Un contexte technique vide, archivé et journalisé est réutilisé si aucun contexte
natif utilisable n’existe ; une création incertaine ne provoque pas de doublon.

La liste couvre les épinglés et jusqu’à 50 discussions récentes non épinglées.
Le backing natif ChatGPT est commun à Chat et Work : ce résultat n’est pas un
inventaire exhaustif des archives. Aucun repli HTTP n’est utilisé.

Validation : 37 tests ciblés réussis sous .NET Framework et sous .NET 10, plus
107 tests de contrat existants. La recette native puis le parcours MCP complet
ont confirmé la lecture de « Certivan — Terminer les mercuriales » dans Syntonomy.
La suite étendue de transfert conserve un échec HTTP 409 déjà reproduit avant
la finalisation de cette fonction ; elle n’est pas déclarée entièrement réussie.

Le paquet portable réutilise le runtime immuable existant. Aucune publication
GitHub n’est effectuée par cette livraison locale.
