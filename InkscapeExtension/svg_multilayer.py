#!/usr/bin/env python3

import copy
import inkex


class SvgMultilayerExtension(inkex.EffectExtension):
    def add_arguments(self, pars):
        pars.add_argument("--extra_layers", type=int, default=3)
        pars.add_argument("--offset_mm", type=float, default=0.5)
        pars.add_argument("--direction", default="outward")
        pars.add_argument("--merge_threshold_mult", type=float, default=0.0)
        pars.add_argument("--inner_paths", default="keep")
        pars.add_argument("--auto_safe_keep_holes", type=inkex.Boolean, default=True)
        pars.add_argument("--safe_keep_holes_cap", type=float, default=0.5)

    def effect(self):
        extra_layers = max(0, int(self.options.extra_layers))
        offset_mm = max(0.0, float(self.options.offset_mm))
        direction = (self.options.direction or "outward").lower()
        merge_threshold_mult = max(0.0, float(self.options.merge_threshold_mult))
        inner_paths = (self.options.inner_paths or "keep").lower()
        auto_safe_keep_holes = bool(self.options.auto_safe_keep_holes)
        safe_keep_holes_cap = max(0.0, float(self.options.safe_keep_holes_cap))

        if merge_threshold_mult > 0.0 or inner_paths != "keep" or not auto_safe_keep_holes or safe_keep_holes_cap != 0.5:
            inkex.errormsg(
                "SVG Multilayer extension note: advanced overlap/hole options are accepted, but this Inkscape path currently uses approximate transform-based offsets. "
                "For exact geometric behavior, use SvgLayering.Cli or SvgLayering.App."
            )

        root = self.document.getroot()

        width_px, height_px = self._resolve_canvas_size(root)
        if width_px <= 0 or height_px <= 0:
            raise inkex.AbortExtension("Cannot resolve SVG canvas size.")

        drawables = self._collect_drawables(root)
        if not drawables:
            raise inkex.AbortExtension("No drawable vector elements were found.")

        originals = [copy.deepcopy(el) for el in drawables]

        for el in drawables:
            parent = el.getparent()
            if parent is not None:
                parent.remove(el)

        wrapper = inkex.Group(id="generated-layers")
        root.append(wrapper)

        layer0 = inkex.Group(id="layer-0")
        for el in originals:
            layer0.append(copy.deepcopy(el))
        wrapper.append(layer0)

        sign = -1.0 if direction == "inward" else 1.0
        offset_px_per_layer = self.svg.unittouu(f"{offset_mm}mm")

        for layer_index in range(1, extra_layers + 1):
            offset_px = sign * layer_index * offset_px_per_layer

            layer_group = inkex.Group(id=f"layer-{layer_index}")
            for source in originals:
                clone = copy.deepcopy(source)
                bbox = source.bounding_box()
                if bbox is not None and bbox.width > 0 and bbox.height > 0:
                    sx = (bbox.width + 2.0 * offset_px) / bbox.width
                    sy = (bbox.height + 2.0 * offset_px) / bbox.height

                    sx = max(sx, 0.01)
                    sy = max(sy, 0.01)

                    cx = bbox.left + (bbox.width / 2.0)
                    cy = bbox.top + (bbox.height / 2.0)
                    tx = cx - (sx * cx)
                    ty = cy - (sy * cy)

                    matrix = f"matrix({sx:.8f} 0 0 {sy:.8f} {tx:.8f} {ty:.8f})"
                    existing_transform = clone.get("transform", "")
                    if existing_transform.strip():
                        clone.set("transform", f"{existing_transform} {matrix}")
                    else:
                        clone.set("transform", matrix)
                layer_group.append(clone)

            wrapper.append(layer_group)

    def _collect_drawables(self, root):
        expr = ".//svg:path | .//svg:rect | .//svg:circle | .//svg:ellipse | .//svg:polygon | .//svg:polyline | .//svg:line"
        all_candidates = root.xpath(expr, namespaces=inkex.NSS)

        ignored = {"defs", "clipPath", "mask", "pattern", "symbol", "marker"}
        result = []
        for el in all_candidates:
            blocked = False
            for parent in el.iterancestors():
                if inkex.utils.get_local_name(parent.tag) in ignored:
                    blocked = True
                    break
            if not blocked:
                result.append(el)

        return result

    def _resolve_canvas_size(self, root):
        view_box = root.get("viewBox")
        if view_box:
            parts = [p for p in view_box.replace(",", " ").split(" ") if p]
            if len(parts) == 4:
                try:
                    return float(parts[2]), float(parts[3])
                except ValueError:
                    pass

        width_attr = root.get("width")
        height_attr = root.get("height")

        if not width_attr or not height_attr:
            return 0.0, 0.0

        try:
            return self.svg.unittouu(width_attr), self.svg.unittouu(height_attr)
        except ValueError:
            return 0.0, 0.0


if __name__ == "__main__":
    SvgMultilayerExtension().run()
