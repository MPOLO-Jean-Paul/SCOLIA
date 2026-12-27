# SCOLIA Pro — évolution par étapes (23 décembre 2026)

Base stable Android : 1.3.43, commit `6ea72e88c6d7b89b278483eb443a239467a0cae3`. Ne pas éditer le numéro de version, fusionner vers la branche officielle, migrer des données réelles ni publier sans autorisation distincte. Travail sur branche de recette avec données exclusivement synthétiques.

## Méthode et garde-fous

- Inventorier les fonctions existantes avant tout ajout. Les modules de présence, planning, sauvegarde, portail apprenant, caisse, dépenses, délibérations et documents existent déjà partiellement ou intégralement. Étendre les chemins existants, pas de doublon.
- Valider chaque phase sur le client natif Windows et Android, métier/API, stockage et synchronisation. Tester les droits serveur indépendamment de la visibilité UI.
- Conserver les paiements, cotes, récépissés, identités et historiques lors des migrations. Simuler perte du réseau, redémarrage, répétition et conflits sur données de test.
- Aucune régression d'anonymat enseignants, d'autorisation inter-établissement ou de confidentialité; ne jamais publier de jetons ou secrets.
- Reprendre la recette de 1.3.43 : tests automatisés métier et clients, parcours, captures 320/390 et 1024/1440, clair/sombre, sans débordement. Distinguer résultats CI des mesures physiques.

## Phases et critères de recette

| Phase | Résultat attendu | Critères essentiels |
|---|---|---|
| 1 – Fiabilité | Centre de synchronisation existant clarifié; sauvegardes chiffrées et restauration vérifiée; journal et appareils sécurisés; réduction de latence | Files isolées par compte/serveur, reprise automatique sans doublon, aucun conflit effacé implicitement, mauvaise clé/intégrité refusées sans mutation, restrictions comptables, révocation serveur, pas de faux statut de sauvegarde; mesurer sur réseau simulé et appareil réel si accessible. |
| 2 – Pédagogie | Délibérations guidées, contrôles avant validation, rentrée et dossiers, documents | Pondérations et cotes manquantes signalées (zéro ≠ absent), passage de classe transactionnel et prévisualisé, historique intact, accès selon rôle, PDF officiels et QR opaques dénués de données d'identité exposées. |
| 3 – Finances | Consolider clôture de caisse, rapprochement, budgets, créances | Reçus et annulations réconciliables; distinction espèces/mobile money, écart justifié, clôture auditée; paiements existants non modifiés, prévisions séparées des encaissements, promoteur agrégé. |
| 4 – Personnel | Cahier de matières, progression, horaires et échéances, justificatifs d'absence | Affectations/horaire cohérents par promotion, enseignant limité à ses cours, GPS et présence existants réutilisés avec droits; aucune collecte de position en arrière-plan non nécessaire. |
| 5 – Extensions | Espace parents, inventaires, multi-établissements, modèles de documents | Parent explicitement lié à son enfant, résultats uniquement publiés, données minimales; inventaire à mouvements audités; vérification d'isolation serveur par établissement; modèles imprimables conformes aux différents cycles. |
| 6 – Expérience | Home par rôle, aide à la configuration, recherche contextuelle, densité adaptée | Moins d'étapes et de menus, chemins accessibles, état hors ligne clair, actions critiques avec confirmation, compatibilité petit écran et thèmes. |

Le présent document fixe la recette, et non une déclaration de fonctionnalités terminées. Vérifier les preuves de chaque PR et tester une intégration avant d'engager une phase dépendante. La livraison officielle reste distincte du développement et de la recette.

## Première correction de performance

Le tableau de bord demandait la journée, puis la liste des sauvegardes, puis leurs paramètres, en série. Les lectures accessoires indépendantes peuvent se dérouler en parallèle; une panne de cette rubrique ne doit pas effacer les indicateurs ou être assimilée à une sauvegarde inexistante. Les contrôles de protection nécessitent une réponse fraîche; les changements de compte et les résultats tardifs doivent rester isolés. Les tests vérifient la concurrence et les cas d'indisponibilité, liste vide vérifiée, planification désactivée et serveur plus ancien. Aucun chronométrage physique n'est revendiqué.
