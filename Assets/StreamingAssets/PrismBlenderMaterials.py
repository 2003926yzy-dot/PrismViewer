"""Restore editable Eevee materials after the final FBX import."""

import json
from pathlib import Path

import bpy
from mathutils import Vector


WHITE = (1.0, 1.0, 1.0, 1.0)
BLACK = (0.0, 0.0, 0.0, 1.0)
CLEAR = (0.0, 0.0, 0.0, 0.0)
SLOT_PROPERTY = 'PrismMaterialSlot'


class ShaderGraph:
    def __init__(self, tree):
        self.tree = tree
        self.nodes = tree.nodes
        self.links = tree.links

    def node(self, kind, label=''):
        node = self.nodes.new(kind)
        node.label = label
        return node

    def input(self, target, source):
        if isinstance(source, bpy.types.NodeSocket):
            self.links.new(source, target)
        else:
            if isinstance(source, (int, float)) and target.type == 'RGBA':
                source = (source, source, source, 1.0)
            target.default_value = source

    def mix(self, a, b, factor=1.0, mode='MIX', label=''):
        node = self.node('ShaderNodeMixRGB', label)
        node.blend_type = mode
        for socket, value in zip(node.inputs, (factor, a, b)):
            self.input(socket, value)
        return node.outputs[0]

    def math(self, operation, a, b, label=''):
        node = self.node('ShaderNodeMath', label)
        node.operation = operation
        self.input(node.inputs[0], a)
        self.input(node.inputs[1], b)
        return node.outputs[0]

    def vector(self, operation, a, b):
        node = self.node('ShaderNodeVectorMath')
        node.operation = operation
        self.input(node.inputs[0], a)
        self.input(node.inputs[1], b)
        return node.outputs['Vector']

    def channel(self, color, channel='Red'):
        node = self.node('ShaderNodeSeparateColor')
        self.input(node.inputs[0], color)
        return node.outputs[channel]

    def emission(self, color):
        node = self.node('ShaderNodeEmission')
        self.input(node.inputs['Color'], color)
        return node.outputs[0]

    def layout(self):
        depth = {}
        for node in self.nodes:
            if node.type == 'OUTPUT_MATERIAL' or node.type == 'GROUP_OUTPUT':
                depth[node] = 0
        for _ in self.nodes:
            for link in self.links:
                if link.to_node in depth:
                    depth[link.from_node] = max(depth.get(link.from_node, 0), depth[link.to_node] + 1)
        rows = {}
        for node in self.nodes:
            column = depth.get(node, 0)
            row = rows.get(column, 0)
            node.location = (-column * 210, -row * 226)
            rows[column] = row + 1


def _group_socket(group, name, socket_type, direction):
    if bpy.app.version < (4, 0, 0):
        sockets = group.inputs if direction == 'INPUT' else group.outputs
        sockets.new(socket_type, name)
    else:
        group.interface.new_socket(name=name, in_out=direction, socket_type=socket_type)


def _toon_lighting_group():
    group = bpy.data.node_groups.new('Prism · Toon Lighting', 'ShaderNodeTree')
    for name, socket_type in (
        ('Base', 'NodeSocketColor'), ('Shadow', 'NodeSocketColor'), ('Light', 'NodeSocketColor'),
        ('Threshold', 'NodeSocketFloat'), ('Softness', 'NodeSocketFloat'),
        ('Influence', 'NodeSocketFloat'), ('Saturation', 'NodeSocketFloat'),
        ('Shade Mask', 'NodeSocketFloat'), ('Ambient Light', 'NodeSocketFloat'),
    ):
        _group_socket(group, name, socket_type, 'INPUT')
    _group_socket(group, 'Color', 'NodeSocketColor', 'OUTPUT')
    _group_socket(group, 'Illumination', 'NodeSocketFloat', 'OUTPUT')
    graph = ShaderGraph(group)
    settings = graph.node('NodeGroupInput').outputs
    output = graph.node('NodeGroupOutput')
    diffuse = graph.node('ShaderNodeBsdfDiffuse', 'Eevee scene lighting')
    diffuse.inputs['Color'].default_value = WHITE
    shader_rgb = graph.node('ShaderNodeShaderToRGB')
    graph.input(shader_rgb.inputs[0], diffuse.outputs[0])
    light = graph.node('ShaderNodeRGBToBW')
    graph.input(light.inputs[0], shader_rgb.outputs['Color'])
    level = graph.math('ADD', light.outputs[0], settings['Ambient Light'])
    level = graph.math('MULTIPLY', level, settings['Shade Mask'])
    step = graph.node('ShaderNodeMapRange', 'Shade threshold')
    step.interpolation_type = 'SMOOTHSTEP'
    graph.input(step.inputs['Value'], level)
    graph.input(step.inputs['From Min'], graph.math('SUBTRACT', settings['Threshold'], settings['Softness']))
    graph.input(step.inputs['From Max'], graph.math('ADD', settings['Threshold'], settings['Softness']))
    tint = graph.mix(settings['Shadow'], settings['Light'], step.outputs[0], label='Toon bands')
    lit = graph.mix(settings['Base'], tint, mode='MULTIPLY')
    hue = graph.node('ShaderNodeHueSaturation')
    graph.input(hue.inputs['Color'], lit)
    graph.input(hue.inputs['Saturation'], settings['Saturation'])
    color = graph.mix(settings['Base'], hue.outputs[0], settings['Influence'])
    graph.input(output.inputs['Color'], color)
    graph.input(output.inputs['Illumination'], light.outputs[0])
    graph.layout()
    return group


def _lerp_color(a, b, factor):
    return tuple(x + (y - x) * factor for x, y in zip(a, b))


def _scale_color(color, factor):
    return (*[value * factor for value in color[:3]], color[3])


class MaterialInputs:
    def __init__(self, slot, directory, graph, loaded_images):
        self.graph = graph
        self.properties = {item['name']: item['value'] for item in slot['properties']}
        self.images = {item['name']: item for item in slot['images']}
        self.directory = directory
        self.loaded_images = loaded_images
        self.uv = graph.node('ShaderNodeTexCoord').outputs['UV']

    def value(self, name, default):
        return self.properties.get(name, [default])[0]

    def color(self, name, default=WHITE):
        return tuple(self.properties.get(name, default))

    def transformed_uv(self, uv, scale=(1.0, 1.0), offset=(0.0, 0.0)):
        if scale != (1.0, 1.0):
            uv = self.graph.vector('MULTIPLY', uv, (*scale, 1.0))
        if offset != (0.0, 0.0):
            uv = self.graph.vector('ADD', uv, (*offset, 0.0))
        return uv

    def image(self, names, default=WHITE, uv=None, transform=True):
        names = (names,) if isinstance(names, str) else names
        item = next((self.images[name] for name in names if name in self.images), None)
        if item is None:
            return default, default[3]
        path = self.directory / item['path']
        key = path.resolve()
        if key not in self.loaded_images:
            image = bpy.data.images.load(str(key), check_existing=False)
            image.colorspace_settings.name = 'sRGB' if item['srgb'] else 'Non-Color'
            self.loaded_images[key] = image
        node = self.graph.node('ShaderNodeTexImage', item['name'])
        node.image = self.loaded_images[key]
        node.extension = {'Clamp': 'EXTEND', 'Mirror': 'MIRROR', 'MirrorOnce': 'MIRROR'}.get(item['wrap'], 'REPEAT')
        node.interpolation = 'Closest' if item['point'] else 'Linear'
        if uv is None:
            uv = self.uv
        if transform:
            scale = item['scale']
            offset = item['offset']
            uv = self.transformed_uv(uv, (scale['x'], scale['y']), (offset['x'], offset['y']))
        self.graph.input(node.inputs['Vector'], uv)
        return node.outputs['Color'], node.outputs['Alpha']


def _eyes(inputs):
    graph = inputs.graph
    uv = inputs.uv
    if inputs.value('_Flip', 0.0) > 0.5:
        uv = inputs.transformed_uv(uv, (-1.0, 1.0), (1.0, 0.0))
    offsets = inputs.color('_IrisUV', (0.0, 0.0, 0.0, 0.0))
    sclera, _ = inputs.image('_BaseTex', uv=uv, transform=False)
    iris_uv = inputs.transformed_uv(uv, offset=offsets[:2])
    iris, iris_alpha = inputs.image('_IrisTex', CLEAR, uv=iris_uv)
    shine_uv = inputs.transformed_uv(uv, offset=offsets[2:])
    shine, shine_alpha = inputs.image('_HighLightTex', CLEAR, uv=shine_uv, transform=False)
    sclera = graph.mix(sclera, inputs.color('_Color'), mode='MULTIPLY', label='Sclera tint')
    eye = graph.mix(sclera, iris, iris_alpha, label='Iris')
    eye = graph.mix(eye, shine, shine_alpha, label='Highlight')
    glow, _ = inputs.image('_EmissionMap', BLACK, uv=iris_uv, transform=False)
    tint = inputs.color('_EmissionColor', BLACK)
    if max(tint[:3]) > 0.0:
        eye = graph.mix(eye, graph.mix(glow, tint, mode='MULTIPLY'), mode='ADD')
    return graph.emission(eye)


def _set_transparency(material):
    if bpy.app.version < (4, 2, 0):
        material.blend_method = 'HASHED'
        material.shadow_method = 'HASHED'
    else:
        material.surface_render_method = 'DITHERED'


def _with_alpha(material, graph, surface, alpha, cutoff=None):
    _set_transparency(material)
    if cutoff is not None:
        alpha = graph.math('GREATER_THAN', alpha, cutoff, 'Alpha cutoff')
    node = graph.node('ShaderNodeMixShader', 'Material coverage')
    graph.input(node.inputs[0], alpha)
    graph.input(node.inputs[1], graph.node('ShaderNodeBsdfTransparent').outputs[0])
    graph.input(node.inputs[2], surface)
    return node.outputs[0]


def _surface(material, slot, inputs, group, role):
    graph = inputs.graph
    base, alpha = inputs.image(('_MainTex', '_BaseMap', '_BaseTex', '_ColorMap', '_ColorTex', '_Albedo'))
    tint = inputs.color('_BaseColor', inputs.color('_Color'))
    dark = inputs.color('_DarkColor', (0.5, 0.5, 0.5, 1.0))
    bright = inputs.color('_BrightColor', WHITE)
    native = slot['shader'].lower().startswith('anim2d3d/')
    has_main_texture = any(name in inputs.images for name in ('_MainTex', '_BaseMap', '_BaseTex'))
    use_material_base = inputs.value('_GameUseMaterialColorBase', float(native and not has_main_texture))
    if use_material_base > 0.0:
        base = graph.mix(base, _lerp_color(dark, tuple(map(max, dark, bright)), 0.25),
                         use_material_base, label='Material-authored base')
    base = graph.mix(base, tint, mode='MULTIPLY', label='Base tint')
    if role == 'unlit':
        color = base
    else:
        shade_on = inputs.value('_ShadeOn', 1.0)
        shade_effect = inputs.value('_ShadeEffect', 0.45)
        shadow_strength = inputs.value('_ShadowStrength', 0.8) * shade_on
        shadow_color = _lerp_color(inputs.color('_ShadowColor', (0.6, 0.65, 0.85, 1.0)), dark, shade_effect)
        shadow = _lerp_color(WHITE, shadow_color, shadow_strength)
        light = _lerp_color(WHITE, _scale_color(bright, 2.0 if role == 'hair' else 1.35), shade_effect)
        toon = graph.node('ShaderNodeGroup', 'Eevee toon response')
        toon.node_tree = group
        threshold = max(0.04, 0.28 + inputs.value('_ShadowThreshold', 0.0) * 0.4)
        softness = max(0.01, inputs.value('_ShadowSmooth', 0.02))
        shade_mask = 1.0
        ambient_light = 0.0
        if role == 'face':
            shadow = _lerp_color(WHITE, inputs.color('_AmbientColor'), shade_effect)
            light = WHITE
            softness = 0.22
        if native:
            # The recovered materials encode neutral illumination around 0.5.
            # ShadeTex guides the terminator; it does not tint the albedo.
            dark_multiplier = tuple(min(channel + 0.5, 1.0) for channel in dark[:3]) + (1.0,)
            light_multiplier = tuple(channel + 0.5 for channel in bright[:3]) + (1.0,)
            shadow = _lerp_color(WHITE, dark_multiplier, shade_effect)
            light = _lerp_color(WHITE, light_multiplier, shade_effect)
            ambient_light, threshold, softness = 0.25, 0.45, 0.05
            if role == 'face' or shade_on <= 0.0:
                shadow = light
            else:
                shade, _ = inputs.image('_ShadeTex', transform=False)
                shade_mask = graph.channel(shade)
        for name, value in {
            'Base': base, 'Shadow': shadow, 'Light': light, 'Threshold': threshold,
            'Softness': softness,
            'Influence': inputs.value('_LightInfluence', 0.18 if role == 'face' else 1.0)
                         * inputs.value('_GameColorStrength', 1.0),
            'Saturation': inputs.value('_GameSaturation', 1.0),
            'Shade Mask': shade_mask, 'Ambient Light': ambient_light,
        }.items():
            graph.input(toon.inputs[name], value)
        color = toon.outputs['Color']
        if not native and shade_on > 0.0 and '_ShadeTex' in inputs.images:
            shade_uv = inputs.uv
            if role == 'hair':
                coords = graph.node('ShaderNodeCombineXYZ', 'Hair shade ramp UV')
                graph.input(coords.inputs['X'], toon.outputs['Illumination'])
                coords.inputs['Y'].default_value = 0.5
                shade_uv = coords.outputs[0]
            shade, _ = inputs.image('_ShadeTex', uv=shade_uv, transform=False)
            color = graph.mix(color, shade, shade_on * (0.35 if role == 'hair' else 0.55),
                              mode='MULTIPLY', label='Authored shade map')
        if '_BlendTex' in inputs.images and '_MaskTex' in inputs.images:
            blend, _ = inputs.image('_BlendTex', transform=False)
            mask, _ = inputs.image('_MaskTex', transform=False)
            amount = graph.math('SUBTRACT', 1.0, graph.channel(mask))
            amount = graph.math('MULTIPLY', amount, 0.45 * inputs.value('_MaskBlend', 1.0))
            color = graph.mix(color, blend, amount, mode='MULTIPLY', label='Material blend mask')
        if use_material_base > 0.0:
            rim_mask, _ = inputs.image(('_RimEffectTex', '_RMask'), BLACK, transform=False)
            spec_mask, _ = inputs.image(('_SpecularMap', '_SPMap'), BLACK, transform=False)
            detail = graph.math('MAXIMUM', graph.channel(rim_mask), graph.channel(spec_mask))
            detail = graph.math('MULTIPLY', detail, 0.72 * use_material_base)
            highlight = tuple(map(max, _scale_color(bright, 0.7), _scale_color(dark, 1.95)))
            color = graph.mix(color, highlight, detail, label='Mask-authored fabric detail')
        if role in ('toon', 'hair'):
            color = _add_highlights(inputs, color, native)
    emission = inputs.color('_EmissionColor', BLACK)
    if max(emission[:3]) > 0.0:
        glow, _ = inputs.image('_EmissionMap', BLACK, transform=False)
        color = graph.mix(color, graph.mix(glow, emission, mode='MULTIPLY'), mode='ADD')
    surface = graph.emission(color)
    clip = inputs.value('_UseAlphaClip', 0.0) > 0.5 or slot['renderType'] == 'TransparentCutout'
    blend = slot['renderType'] == 'Transparent' or inputs.value('_BlendSrcFactor', 1.0) == 5.0
    if clip or blend:
        alpha = graph.math('MULTIPLY', alpha, tint[3])
        cutoff = inputs.value('_AlphaCutoff', inputs.value('_Cutoff', 0.05)) if clip else None
        surface = _with_alpha(material, graph, surface, alpha, cutoff)
    return surface


def _add_highlights(inputs, color, native):
    graph = inputs.graph
    rim_intensity = inputs.value('_RimIntensity', 0.25 if native and '_RimTex' in inputs.images else 0.0)
    if rim_intensity > 0.0:
        layer = graph.node('ShaderNodeLayerWeight')
        layer.inputs['Blend'].default_value = 0.5
        facing = layer.outputs['Facing']
        strength = graph.math('POWER', facing, inputs.value('_RimPower', 3.0))
        mask, _ = inputs.image(('_RimEffectTex', '_RMask'), transform=False)
        strength = graph.math('MULTIPLY', strength, graph.channel(mask))
        strength = graph.math('MULTIPLY', strength, rim_intensity)
        coords = graph.node('ShaderNodeCombineXYZ', 'Rim ramp UV')
        graph.input(coords.inputs['X'], facing)
        coords.inputs['Y'].default_value = 0.5
        rim, _ = inputs.image('_RimTex', inputs.color('_RimColor'), uv=coords.outputs[0], transform=False)
        color = graph.mix(color, rim, strength, mode='ADD', label='View-dependent rim')
    spec_intensity = inputs.value('_SpecularIntensity', 0.20 if native and '_SpecularMap' in inputs.images else 0.0)
    if spec_intensity > 0.0:
        highlight = graph.node('ShaderNodeBsdfGlossy', 'Light-dependent highlight')
        highlight.inputs['Color'].default_value = WHITE
        mask, _ = inputs.image(('_SpecularMap', '_SPMap'), transform=False)
        roughness = graph.channel(mask, 'Green') if native else inputs.value('_Roughness', 0.5)
        graph.input(highlight.inputs['Roughness'], roughness)
        highlight_rgb = graph.node('ShaderNodeShaderToRGB')
        graph.input(highlight_rgb.inputs[0], highlight.outputs[0])
        strength = graph.math('MULTIPLY', graph.channel(mask), spec_intensity)
        reflected = graph.mix(highlight_rgb.outputs[0], inputs.color('_SpecularColor'), mode='MULTIPLY')
        color = graph.mix(color, reflected, strength, mode='ADD', label='Masked highlight')
    return color


def _shader_role(shader, name):
    shader = shader.lower()
    if shader == 'prism/scenepreview':
        return 'stage'
    if shader == 'giken/3d/texture_add_scroll_lightadjust' and name == 'M_Stage_000500_ScreenFrame_light':
        return 'stage-led'
    if shader == 'custom/allinone(particlesystem)' and name == 'M_Screen_FuySOS':
        return 'stage-opening'
    if not shader.startswith('anim2d3d/') and shader not in {
        'prism/toon', 'prism/face', 'prism/hair', 'prism/eyeball', 'prism/viewerunlit', 'prism/viewerdepthonly',
    }:
        return None
    if any(part in shader for part in ('masktexture', 'depthonly', 'fakeshadow')):
        return 'mask'
    if 'eyeball' in shader:
        return 'eye'
    if 'hair' in shader:
        return 'hair'
    name = name.lower()
    if any(part in shader for part in ('unlit', 'maskedrigid')) or name.startswith(
        ('m_eyebrow', 'm_eyelash', 'm_faceline', 'm_mouthline', 'm_teeth_tongue'),
    ):
        return 'unlit'
    if 'face' in shader or 'maskblend' in shader or name.startswith(('m_face', 'faceskin')):
        return 'face'
    return 'toon'


def _stage_surface(material, inputs, role):
    graph = inputs.graph
    if role == 'stage-opening':
        return graph.emission(inputs.color('_Color'))
    color, alpha = inputs.image('_MainTex')
    if role == 'stage-led':
        if '_LightTex' not in inputs.images or '_MainTex' not in inputs.images:
            raise RuntimeError('Missing SOS stage LED textures')
        dots, _ = inputs.image('_LightTex')
        mask = graph.channel(dots)
        tint = inputs.color('_Color')
        color = graph.mix(color, tint, mode='MULTIPLY', label='LED tint')
        # The overlay contributes light through the dot mask without hiding
        # the separately bound video panel or writing a solid wall of depth.
        intensity = graph.math('MULTIPLY', mask, inputs.properties['_Intensity'][0], label='LED intensity')
        fill = graph.emission(graph.mix(BLACK, color, intensity, label='LED mask'))
        output = graph.node('ShaderNodeAddShader', 'Additive LED panel')
        graph.input(output.inputs[0], graph.node('ShaderNodeBsdfTransparent').outputs[0])
        graph.input(output.inputs[1], fill)
        if bpy.app.version < (4, 2, 0):
            material.blend_method = 'BLEND'
            material.shadow_method = 'NONE'
        else:
            material.surface_render_method = 'BLENDED'
        return output.outputs[0]
    color = graph.mix(color, inputs.color('_BaseColor'), mode='MULTIPLY', label='Stage tint')
    surface = graph.emission(color)
    if inputs.value('_SceneCutout', 0.0) > 0.5:
        return _with_alpha(material, graph, surface, alpha, inputs.value('_SceneCutoff', 0.5))
    return surface


def _preview_lighting(scene):
    scene.render.engine = 'BLENDER_EEVEE_NEXT' if (4, 2, 0) <= bpy.app.version < (5, 0, 0) else 'BLENDER_EEVEE'
    scene.view_settings.view_transform = 'Standard'
    scene.view_settings.look = 'None'
    sun = bpy.data.lights.new('Prism Key', 'SUN')
    sun.energy = 2.3
    sun.angle = 0.16
    obj = bpy.data.objects.new(sun.name, sun)
    scene.collection.objects.link(obj)
    obj.rotation_euler = Vector((-0.28, 0.38, -0.82)).to_track_quat('-Z', 'Y').to_euler()


def _preview_outlines(scene, materials):
    if not materials or not bpy.app.build_options.freestyle:
        return
    collection = bpy.data.collections.new('Prism Outline Objects')
    scene.collection.children.link(collection)
    for obj in scene.objects:
        if obj.type == 'MESH' and any(slot.material in materials for slot in obj.material_slots):
            collection.objects.link(obj)
    scene.render.use_freestyle = True
    for view_layer in scene.view_layers:
        settings = view_layer.freestyle_settings
        lines = settings.linesets[0] if settings.linesets else settings.linesets.new('Prism Silhouettes')
        lines.name = 'Prism Silhouettes'
        lines.select_by_collection = True
        lines.collection = collection
        lines.select_silhouette = True
        lines.select_border = False
        lines.select_crease = False
        style = lines.linestyle
        style.thickness = 0.7
        style.alpha = 0.65
        modifier = style.color_modifiers.new('Material outline color', 'MATERIAL')
        modifier.material_attribute = 'LINE'
        modifier.use_ramp = False


def restore_materials(scene, manifest_path, objects=None):
    manifest_path = Path(manifest_path)
    with manifest_path.open(encoding='utf-8-sig') as source:
        manifest = json.load(source)
    if manifest['version'] != 1:
        raise RuntimeError('Unsupported Prism material manifest version: %s' % manifest['version'])
    slots = {slot['id']: slot for slot in manifest['materials']}
    materials = {
        slot.material for obj in (scene.objects if objects is None else objects)
        if obj.type == 'MESH' for slot in obj.material_slots
        if slot.material is not None and SLOT_PROPERTY in slot.material
    }
    if slots and not materials:
        raise RuntimeError('No Prism material IDs survived FBX import')
    unknown = sorted(material.name for material in materials if material[SLOT_PROPERTY] not in slots)
    if unknown:
        raise RuntimeError('Unknown Prism material IDs in final FBX: ' + ', '.join(unknown))

    group = None
    loaded_images = {}
    counts = {}
    outlined = set()
    for material in sorted(materials, key=lambda item: item[SLOT_PROPERTY]):
        slot = slots[material[SLOT_PROPERTY]]
        role = _shader_role(slot['shader'], slot['name'])
        if role is None:
            continue
        counts[role] = counts.get(role, 0) + 1
        if group is None and role in ('toon', 'hair', 'face'):
            group = _toon_lighting_group()
        material.use_nodes = True
        material.node_tree.nodes.clear()
        graph = ShaderGraph(material.node_tree)
        output = graph.node('ShaderNodeOutputMaterial')
        if role == 'mask':
            _set_transparency(material)
            if bpy.app.version < (4, 2, 0):
                material.shadow_method = 'NONE'
            surface = graph.node('ShaderNodeBsdfTransparent').outputs[0]
        else:
            inputs = MaterialInputs(slot, manifest_path.parent, graph, loaded_images)
            material.use_backface_culling = inputs.value('_Cull', 0.0) == 2.0
            material.diffuse_color = inputs.color('_BaseColor', inputs.color('_Color'))
            material.line_color = inputs.color('_OutlineColor', (0.045, 0.035, 0.055, 1.0))
            if role in ('toon', 'hair') and inputs.value('_OutlineWidth', 0.0) > 0.0:
                outlined.add(material)
            if role.startswith('stage'):
                surface = _stage_surface(material, inputs, role)
            else:
                surface = _eyes(inputs) if role == 'eye' else _surface(material, slot, inputs, group, role)
        graph.input(output.inputs['Surface'], surface)
        graph.layout()

    if counts.keys() - {'stage', 'stage-led', 'stage-opening'} and objects is None:
        _preview_lighting(scene)
        _preview_outlines(scene, outlined)
    # Remove the now-unused FBX composites before Blender packs images into the file.
    for image in list(bpy.data.images):
        if image.source == 'FILE' and image.users == 0:
            bpy.data.images.remove(image)
    print('[BlenderMaterials] restored %s, textures=%d' % (counts, len(loaded_images)))
