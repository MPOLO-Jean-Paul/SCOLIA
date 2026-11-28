# Lecture et espacement des interfaces clientes

Les préférences appartiennent à l'appareil, comme la police et la taille du texte. Elles ne sont ni des permissions, ni un réglage commun à l'établissement. Tous les comptes disposent de **Paramètres → Texte et polices**.

L'interligne ajoute de l'espace entre les lignes à leur hauteur naturelle. Il n'impose pas la hauteur du texte courant aux titres. L'espacement multiplie les distances verticales des contenus souples ; les barres horizontales, les panneaux à hauteur fixe et les modèles internes des boutons restent dimensionnés pour leur usage. Les zones tactiles ne sont pas réduites par ce choix.

Les ressources `ReadingLineSpacing` et `ContentGap1` à `ContentGap32` s'actualisent sans reconstruire les pages, changer la navigation ou perdre une saisie. Une nouvelle vue peut utiliser ces ressources pour ses distances verticales. Les valeurs par défaut reproduisent les distances précédentes.

Les deux valeurs simples sont ajoutées à la sauvegarde atomique existante des préférences. Une ancienne sauvegarde les initialise à 1. Les valeurs non finies reviennent à 1 et les valeurs hors plage sont bornées. Le bouton de rétablissement local ne change que ces deux valeurs ; le rétablissement général du poste les inclut aussi.

La capture native `lecture-espacement` exerce les curseurs et leurs incréments au clavier (flèches et touches de page), la hauteur réellement rendue des lignes, les distances, la persistance, les anciens fichiers, le rétablissement, le défilement et le dialogue du ruban. Elle couvre les thèmes clair et sombre, les largeurs 320, 390, 820 et 1280 points, et le texte jusqu'à 160 %. Les parcours des quatre métiers complètent ce contrôle avec les deux réglages au maximum en modes mixte et séparé.
