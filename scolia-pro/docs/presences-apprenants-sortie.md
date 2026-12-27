# Appel quotidien des apprenants — lot suivant (non publié)

## Règle métier confirmée
Un seul appel à la sortie par établissement, année scolaire, promotion et date de Lubumbashi (UTC+02). Pas de registre par cours ni par enseignant. Le service réemploie les tables historiques `JoursDeCours` et `Presences`, avec leurs clés uniques existantes. Les brouillons du registre enseignant ne produisent pas d'absences implicites et ne sont pas comptés comme statistiques officielles. La validation définitive exige un statut explicite de chaque apprenant éligible (présent, absent, retard ou absence justifiée déjà saisie par le secrétariat). Les exclus disciplinaires restent distincts.

## Autorisations et anonymat
Le serveur vérifie le compte actif, le remplacement du code provisoire, l'enseignant en activité, la promotion active et l'attribution de cours (ITM/IM) ou de branche/EC (EPST/LMD). La liste ne contient que les noms et une clé aléatoire de registre indépendante de l'identifiant d'inscription, de la grille de notes, du matricule et du code anonyme. Cette clé stable est stockée avec l'inscription, n'est pas une autorisation, et n'est jamais incluse dans les DTO de notes. L'organigramme, les données financières et les coordonnées parentales restent inaccessibles.

Le secrétariat peut consulter et corriger le même registre via son accès existant ; une correction d'un registre enseignant requiert l'identifiant de journée et sa révision courante. Le parcours superviseur est indépendant, en lecture seule, et exige le droit dédié `presences.apprenants.lire` ou le droit administratif historique. Les mécanismes historiques de confirmation de jours administratifs sans registre enseignant ne sont pas modifiés.

## Concurrence et hors connexion
Chaque dépôt inclut explicitement la date, l'identité école/année, l'identifiant de journée éventuel et la révision, l'empreinte de la liste, et un identifiant idempotent. Le moteur transactionnel réévalue le registre, la liste et l'attribution actuelle avant écriture. Un dépôt identique rejoué reçoit son reçu, un dépôt concurrent/modifié est refusé (409) avec possibilité de vérifier la saisie. Les traces contiennent l'auteur et les changements de statut, sans commentaire sensible. Un appel enseignant validé ne peut plus être modifié par un enseignant.

Le cache local chiffré est borné aux promotions attribuées. La préparation automatique copie le registre en plus des feuilles anonymes, sans importer de dossiers nominatifs complets. Même un lendemain hors connexion, une ancienne liste autorisée fournit des lignes **non pointées**, jamais les statuts du jour précédent. Le serveur revalide la composition de la classe et la journée à la synchronisation. Un dépôt en attente n'est pas publié ; aucune nouvelle modification n'est envoyée pour cette journée tant que l'acquittement ou le conflit n'est pas vérifié. Le reçu métier actualise le cache, pas un simple HTTP 202. Les opérations refusées restent identifiables dans l'écran de synchronisation existant.

## Recette synthétique
- `StudentDailyAttendanceApiTests` : enseignants de la même classe, autre promotion, secrétaire, comptable, promoteur, anonyme, conflit et rejeu, correction administrative, absence non imputée dans un brouillon passé.
- `StudentAttendanceOfflineTests` : lendemain hors ligne, isolation du compte, journal durable, attestation du serveur.
- `Scolia.Bureau.Captures ... appel-sortie` : écran Avalonia réel sur 320/390/412 px, comptes, noms et cache fictifs.
- Migration additive `20261227140000_DailyStudentAttendance`; le déploiement doit suivre les procédures habituelles de sauvegarde vérifiée. Aucun changement de données scolaires réelles ni de publication dans ce lot de travail.
