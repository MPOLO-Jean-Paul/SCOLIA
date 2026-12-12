# SCOLIA Pro mobile — stabilité réseau, rapport de chantier
Date : 12 décembre 2026. Base de distribution 1.3.25, commit d72821c.
PR de travail : #248. Aucun déploiement ni changement de signature ou de données scolaires.

## Lot 1 : transport et continuité
- HTTP 101 ne masque plus une erreur postérieure à la négociation WebSocket.
- Renouvellement des connexions décalé aléatoirement entre 50 et 55 minutes, sans garantie de non-coïncidence.
- Une vérification de la configuration inchangée ne redémarre plus les voies déjà en reprise.
- Le watchdog existant peut restaurer une tâche de transport terminée indépendamment de l'autre voie.
- Une requête ne bascule qu'une fois vers l'autre relais ; la préférence est mémorisée seulement après une réponse non identifiée comme panne de transport.
- Le statut réseau est placé dans une grille à largeur contrainte, avec retour à la ligne.
- Nouveau test local avec deux vrais relais, session authentifiée, coupure du principal, retour au principal et conservation de l'autorisation.

## Matrice de suivi (les corrections ne sont pas encore validées sur le dernier SHA)
1. Diagnostic et mesures : diagnostic corrigé ; mesures de production à obtenir.
2. WebSocket et heartbeat : mécanismes présents ; test de liaison prolongée à réaliser.
3. Reconnexion : corrections de renouvellement et de watchdog ; CI à confirmer.
4. Redondance Cloudflare/Render : deux voies existantes, basculement corrigé ; test réel ajouté, CI à confirmer.
5. Continuité Wi-Fi/4G : observateur Android existant ; test physique à faire.
6. Service Android en arrière-plan : watchdog existant ; test veille/Doze à faire.
7. Sessions et jumelage : test de conservation ajouté ; révocation doit rester effective.
8. Cache local chiffré : mécanismes existants ; inventaire des écrans et tests par rôle à faire.
9. File d'opérations hors connexion : tests existants ; essais de redémarrage et reprise à étendre.
10. Synchronisation et conflits : vérifier reconnexion, opérations en attente et conflits sans écraser les données.
11. Idempotence des écritures financières : tests existants ; vérifier accusé perdu et panne des deux voies, sans doublon.
12. Ergonomie et recette finale : statut corrigé ; valider les écrans, APK ARM signé, mise à niveau et fonctionnement prolongé.

## Portes de validation
CI du dernier commit ; essais isolés avec données fictives ; deux clients et rôles distincts, coupure et retour des deux relais, session sans nouveau QR, révocation effective, absence de doublon et perte de données, Wi-Fi/4G, veille et redémarrage sur Android physique, test prolongé. Aucun secret ou donnée réelle dans les journaux. Les services gratuits ne garantissent pas une disponibilité permanente ; la continuité locale est indispensable.
Accès Render : espace de travail non sélectionné ; aucun journal de production vérifié. Aucun accès Cloudflare connecté identifié. Ne pas considérer la cause de la rupture initiale comme confirmée.

## Lot 2 — service Android et reprise réseau
- Restauration d'une instance locale arrêtée, sans conserver un objet d'hébergement obsolète.
- Signal de reprise WSS lors du retour du réseau Android, sans interrompre une voie déjà connectée.
- Test spécifique de notifications répétées non ajouté (écriture bloquée) ; validation Android physique encore requise.

## Lot 3 — continuité hors connexion
- La reprise de l'outbox utilise un instantané du compte et s'arrête si le cache ou le compte change.
- Une rupture de flux réseau ou un délai interne est traité comme une coupure, sans solder l'écriture ; l'annulation explicite reste distincte.
- Le worker Android ne déclare plus réussi un lot interrompu par Android ou par son budget de temps.
- Test loopback : réponse HTTP 200 tronquée avant la fin du corps, conservation de l'opération et de sa clé après réouverture du journal.
- Les transactions SQLite chiffrées, les conflits distincts et l'idempotence financière existaient déjà ; aucune modification du calcul des montants ou de la politique de révocation.
- Tous les nouveaux changements restent à compiler et tester sur le dernier SHA. La charge prolongée, les conflits multi-postes et les essais de perte d'accusé financier restent à vérifier.

## Lot 4 — doublons locaux et conflits
- Le service d'encaissement dispose déjà d'une sérialisation des écritures et d'une vérification métier de la clé d'idempotence. Aucun changement des montants, autorisations ou règles d'affectation.
- Déduplication atomique des tentatives locales strictement identiques (compte, clé, méthode, chemin, corps), en conservant l'identifiant du journal existant.
- Une clé vide, un autre compte ou un contenu différent ne sont pas assimilés à la même opération.
- Test de deux instances concurrentes du journal, conservation d'un contenu différent et isolation des comptes.
- Les tests de concurrence entre deux appareils physiques, de conflit de paiement et de disponibilité prolongée ne sont pas encore validés. Ne pas publier avant les contrôles du dernier commit.

## Lot 5 — charge réseau et flux direct
- Sonde de santé des postes distants espacée de 3 à 12 secondes : 20 à 5 sondes par minute en régime idéal, hors autres échanges. Le LAN garde 3 secondes ; la boucle de reprise hors ligne garde 5 secondes.
- Lorsque l'hôte atteint sa limite de 16 traitements simultanés, retour chiffré HTTP 503 au lieu d'ignorer silencieusement la demande ; aucune écriture métier exécutée pour cette demande.
- Ouverture du flux direct limitée à 45 secondes par Internet et 8 secondes en local ; le flux établi reste soumis au jeton de session.
- Limites conservées : 16 clients simultanés par salle sur le relais Render et 120 nouvelles requêtes/minute par IP. Aucun assouplissement des protections ni changement d'infrastructure.
- Le débit réel, la consommation de batterie et la charge multi-postes restent à mesurer ; aucune économie réelle chiffrée n'a été observée. Les tests de saturation et de flux prolongés restent à réaliser. Pas de publication.

## Lots 6 à 10 — autonomie mobile et validation
- Tests Cloudflare de récupération de capacité après déconnexion réussis sur 2ec5637 ; simulation, sans déploiement.
- Démarrage Internet : pour un mobile disposant d'un compte local mémorisé, limiter la sonde initiale à quatre secondes. En LAN, proposer la connexion locale avant une recherche supplémentaire si le serveur ne répond pas.
- Correction CA1068 constatée par GitHub Actions : préserver la surcharge historique de IsRunningAsync et placer CancellationToken en dernier. Test adapté.
- Préparation automatique des dossiers, des comptes financiers autorisés et des feuilles anonymes : distinguer les droits et préparer les deux espaces des comptes mixtes, sans déclarer la copie complète si une partie manque.
- Survol des menus mobiles concernés neutralisé, retour à l'appui conservé. Validation visuelle réelle encore nécessaire.
- Les copies locales ne contiennent que les ressources déjà obtenues. Un compte créé mais jamais authentifié sur cet appareil ne bénéficie pas automatiquement d'une session hors ligne. Le service Cloudflare central de sections et la boîte de dépôt ne constituent pas une réplique complète des données métiers : les nouvelles opérations des autres postes ne sont pas toutes consultables lorsque le serveur principal est éteint.
- Recette indispensable : première connexion autorisée, préparation, arrêt complet du serveur, redémarrage de l'application cliente, lecture et saisies autorisées, restauration du serveur et contrôle des conflits. Pas de publication avant validation.

## Lots 11 à 13 — validation des copies hors ligne
- Préchargement des chemins exacts des tableaux de bord et de leurs filtres par défaut, avec actualisation des ressources de synthèse à la reconnexion.
- Préparation manuelle alignée sur les droits des comptes mixtes.
- Test central simulé : deux appareils partagent les modifications de sections ; les suites API centrale, contraintes D1 et relais ont réussi sur 4f2f0e7. Aucun déploiement central.
- Séparation des lectures d'affichage (cache de secours) et des lectures de préparation (confirmation effective HTTP du serveur). Une limitation 429 ou redirection 302 ne confirme plus une ancienne copie comme fraîche. Le cache déjà disponible reste intact.
- Deux cas de non-régression ajoutés ; validation du dernier commit nécessaire.
- Restent notamment les règles métier et les migrations centrales des apprenants, paiements et notes, les tests physiques et la signature APK. Ne pas présenter le prototype de sections comme une base scolaire centrale complète.
