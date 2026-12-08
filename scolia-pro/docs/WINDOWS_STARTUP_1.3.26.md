# Correctif Windows — candidat 1.3.26

- Le tag 1.3.25 ne contient pas d'installateur Windows publié. Vérifier la provenance du binaire signalé.
- Validation impérative avec l'installateur complet (SCOLIA.exe et SCOLIA-Serveur.exe), non avec le client MSIX seul.
- Tester sur Windows x64 : première installation hors ligne sur données fictives ; écran de configuration ; création d'un établissement fictif ; redémarrage ; reprise d'une installation existante avec copie de base fictive ; service Windows déjà installé (actif/arrêté) ; exécutable serveur manquant ; port occupé ; processus qui quitte prématurément ; absence d'Internet ; reprise après erreur ; absence de doublon de serveur.
- Mesurer le temps entre lancement et fenêtre visible, puis jusqu'au serveur prêt. Objectif indicatif : fenêtre en 3 secondes sur machine de référence, sans raccourcir artificiellement les migrations SQLite.
- Ne pas supprimer de base ou changer les identités/signatures. Ne pas fusionner/publier avant tests et validation Authenticode du programme Windows. Le numéro produit reste inchangé sur cette branche de correction jusqu'à préparation de la publication.
