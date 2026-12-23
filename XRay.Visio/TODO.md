# XRay.Visio: what is missing

Not drawn, or drawn more simply than in Visio:

- Custom line patterns, fill patterns and line ends (`USE("...")` masters of the document): a solid line, a solid fill, no arrow.
- Bevels, glow, reflections, soft edges, sketch, 3-D rotation, inner shadows. Shadows of pictures and groups follow the shapes in them.
- Gradient lines are drawn in the colour of the line.
- EMF+ records: the plain EMF records beside them are played. A metafile with EMF+ records alone draws nothing.
- Compound lines (double, triple) are single lines.
- Vertical East Asian text (`TextDirection`) is turned as a block.
- Asian and complex-script font cells choose the font per character range only by what the font can show.

Estimated, because the specification gives names and no numbers:

- the shapes and lengths of the 45 arrowheads for the seven sizes, the dash lengths of the 23 line patterns, the cells of fill patterns 2 to 24;
- the size of small capitals and of sub- and superscript;
- the blur of a shadow.

Not read:

- a damaged ZIP directory is not rebuilt; such a file is refused;
- reviewers' markup pages, data connections and data graphics rules (their shapes are drawn), VBA projects;
- pages of files protected with rights management.
