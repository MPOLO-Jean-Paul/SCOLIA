# Seuils de passage — SCOLIA Web

Règles métier demandées par le propriétaire le 15 décembre 2026 :

| Profil | Mesure | Seuil minimal |
|---|---|---|
| ITM / IEM | Pourcentage général ET réussite de tous les cours | 60 % au total et au moins 50 % du maxima de chaque cours |
| EPST (complexe scolaire) | Pourcentage général | 50 % |
| ESU / LMD | Crédits effectivement validés sur une année de 60 crédits | 45 / 60 |

Le seuil est inclusif. En ITM/IEM, aucun cours en échec n'est admis, même si le total atteint ou dépasse 60 %. Le seuil individuel de 50 % du maxima est celui du moteur natif existant, appliqué aux points retenus après appui. Une cote manquante rend le résultat incomplet. La fonction scolia_promotion_threshold_met vérifie seulement le seuil; scolia_promotion_eligible est la fonction de référence pour la condition cumulative de passage. En ESU, 45 crédits acquis ne signifient pas une moyenne de 75 %. Les crédits non acquis (au plus 15 lors d'un passage avec dettes) restent à régulariser. Le seuil ne vaut pas décision officielle de jury et ne dispense pas de vérifier la complétude du dossier, les règles de repêchage, de validation d'UE et de fin de cycle applicables.

Le calcul provisoire ITM utilise scolia_promotion_eligible, et indique les causes d'ajournement. L'ancien moteur natif ne fait pas encore de l'absence d'échecs une condition générale de réussite : sa mise en conformité doit être traitée séparément. Les profils EPST et ESU affichent leur règle, mais leurs moteurs complets de cotation et délibération restent à implémenter. Aucun passage automatique ni résultat fictif n'est créé. Les éditions natives restent inchangées.