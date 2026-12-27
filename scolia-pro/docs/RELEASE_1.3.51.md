# SCOLIA Pro 1.3.51 — candidat de recette, non publié

Base officielle Android 1.3.50 : `62707a1255833fc6808a68274149eac9d7c35ab5`.
Cette branche de recette n'autorise aucune publication officielle, aucune mise à jour de production ni déploiement externe. Les artefacts éventuels sont uniquement de validation ; ne pas les installer sur un établissement réel.

## Lots réunis

- PR #343, `fff68c340a56c70023b45c3c18886359aedc7f4b` : cartes d'identité et cohérence des identifiants, exports, contrôles de mise en page.
- PR #344, `352365a935d1128eb769f6dda132003f92b245c7` : appel quotidien nominatif unique par promotion/date, brouillon hors ligne, validation et supervision en lecture.
- PR #345, `e24f78567365cdde9a47793161bf50f9cbdfa9ab` : proviseur et préfet ITM/IEM seulement, horaires réels, charge de cours, délégations, présence et prestations contrôlées, contrat et brouillon de paie.
- Intégration : un compte composite conserve les cours attribués et peut consulter les appels de l'établissement sans modifier le registre via le canal de supervision. Aucun droit nouveau en université.
- Migration additive : préserver dossiers, cotes, reçus, salaires passés et anciens horaires. Sauvegarde vérifiée avant une éventuelle installation réelle.

## Recette locale synthétique du code métier intégré avant renumérotation

29 tests API/domaine ciblés, dont upgrade d'une base antérieure peuplée et contrôle des clés étrangères : réussis. 1 079 tests natifs de Bureau : réussis. 36 captures natives clair/sombre à 320, 390, 412 et 1280 px : réussies. Aucun transfert de données réelles.

La CI Pro de #343 a été interrompue par son plafond de 40 minutes (10:36:01–11:16:13 UTC, job 161084563716) ; ce n'est pas une preuve de défaut fonctionnel ni de validation complète. La recette intégrée conserve toutes les étapes et porte uniquement le délai du job qualité à 60 minutes sur runner standard. Attendre toutes les vérifications du commit candidat avant toute décision séparée de publication. Les gardes Android officiel et Windows signé ne sont pas affaiblies.
