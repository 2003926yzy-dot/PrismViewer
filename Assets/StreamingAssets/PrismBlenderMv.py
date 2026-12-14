"""Assemble the exported stage, performer and synced MV tracks in Blender."""

from collections import defaultdict
import json
from math import radians, tan, ceil
from pathlib import Path

import bpy
from mathutils import Matrix, Quaternion, Vector

from PrismBlenderMaterials import restore_materials


def basis_change(value):
    # Match the SDK's DirectX -> MayaYUp conversion followed by Blender's
    # FBX Y-up -> Z-up import. This also maps the stage geometry and actor.
    return Vector((-value.x, -value.z, value.y))


def transform(obj, sample):
    position = sample['position']
    obj.location = basis_change(Vector((position['x'], position['y'], position['z'])))
    rotation = sample['rotation']
    rotation = Quaternion((rotation['w'], rotation['x'], rotation['y'], rotation['z']))
    forward = basis_change(rotation @ Vector((0, 0, 1)))
    up = basis_change(rotation @ Vector((0, 1, 0)))
    obj.rotation_mode = 'QUATERNION'
    orientation = Matrix((forward.cross(up), up, -forward)).transposed().to_quaternion()
    if obj.rotation_quaternion.dot(orientation) < 0:
        orientation.negate()
    obj.rotation_quaternion = orientation


def set_interpolation(owner, mode, cuts=()):
    for curve in owner.animation_data.action.fcurves:
        for point in curve.keyframe_points:
            point.interpolation = 'CONSTANT' if round(point.co.x) in cuts else mode


def visibility(obj, frame, visible, animate):
    for property_name in ('hide_viewport', 'hide_render'):
        setattr(obj, property_name, not visible)
        if animate:
            obj.keyframe_insert(property_name, frame=frame)
    if animate:
        set_interpolation(obj, 'CONSTANT')


def light_tracks(scene, tracks, frame_at, animate):
    # The standalone model preview adds a neutral key. Use the stage's lights in the MV.
    if tracks:
        preview = scene.objects.get('Prism Key')
        if preview:
            bpy.data.objects.remove(preview, do_unlink=True)
    types = {'Directional': 'SUN', 'Point': 'POINT', 'Spot': 'SPOT'}
    for track in tracks:
        name, light_type = track['name'], types[track['type']]
        light = bpy.data.lights.new(name, light_type)
        obj = bpy.data.objects.new(name, light)
        scene.collection.objects.link(obj)
        previous = None
        for sample in track['frames']:
            current = (sample['position'], sample['rotation'], sample['color'], sample['intensity'], sample['angle'])
            if current == previous:
                continue
            previous = current
            transform(obj, sample)
            light.color = tuple(sample['color'][component] for component in 'rgb')
            light.energy = sample['intensity']
            if light_type == 'SPOT':
                light.spot_size = radians(sample['angle'])
            if animate:
                frame = frame_at(sample['time'])
                for name in ('location', 'rotation_quaternion'):
                    obj.keyframe_insert(name, frame=frame)
                for name in ('color', 'energy') + (('spot_size',) if light_type == 'SPOT' else ()):
                    light.keyframe_insert(name, frame=frame)
        if animate:
            set_interpolation(obj, 'CONSTANT')
            set_interpolation(light, 'CONSTANT')


def movie_material(obj, data, directory, fps, frame_at):
    image = bpy.data.images.load(str(directory / 'Media' / data['movie']), check_existing=True)
    material = bpy.data.materials.new(obj.name + ' Movie')
    material.use_nodes = True
    graph = material.node_tree
    graph.nodes.clear()
    movie = graph.nodes.new('ShaderNodeTexImage')
    movie.image = image
    movie.image_user.use_auto_refresh = True
    start = frame_at(data['start'])
    movie.image_user.frame_start = start
    movie.image_user.frame_duration = max(image.frame_duration, frame_at(data['end']) - start + 1)
    # ImageUser advances one movie frame per scene frame. Match the source's
    # authored frame rate when (for example) baking a 30 fps screen at 60 fps.
    source_frame = f'floor((frame - {start}) * {data["fps"] / fps:.10g} + {data["offset"] * data["fps"]:.10g} + 0.00001)'
    if data['loop']:
        source_frame = f'({source_frame} % {image.frame_duration})'
    movie.image_user.driver_add('frame_offset').driver.expression = f'{source_frame} - (frame - {start})'
    emission = graph.nodes.new('ShaderNodeEmission')
    output = graph.nodes.new('ShaderNodeOutputMaterial')
    graph.links.new(movie.outputs['Color'], emission.inputs['Color'])
    graph.links.new(emission.outputs[0], output.inputs['Surface'])
    if not obj.material_slots:
        obj.data.materials.append(material)
    slot = obj.material_slots[0]
    slot.link = 'OBJECT'
    slot.material = material
    return image


def assemble_mv(scene, manifest, output, import_fbx):
    with Path(manifest).open(encoding='utf-8-sig') as file:
        mv = json.load(file)
    fps_nominal, fps_base = scene.render.fps, scene.render.fps_base
    fps = fps_nominal / fps_base
    def frame_at(time):
        return scene.frame_start + int(ceil(time * fps - 0.001))
    animate = len(mv['shots']) > 1
    performers = [obj for obj in scene.objects if obj.type == 'MESH']
    existing = set(scene.objects)
    import_fbx(mv['stage'])
    # The geometry-only stage FBX has its own default frame rate. Keep the
    # character bake's rate for camera keys, screen playback and the audio strip.
    scene.render.fps, scene.render.fps_base = fps_nominal, fps_base
    stage = [obj for obj in scene.objects if obj not in existing]
    if not any(obj.type == 'MESH' for obj in stage):
        raise RuntimeError('MV stage FBX has no meshes')
    stage_collection = bpy.data.collections.new('Live Stage')
    scene.collection.children.link(stage_collection)
    stage_objects = {obj.name: obj for obj in stage}
    for obj in stage:
        stage_collection.objects.link(obj)
        for collection in list(obj.users_collection):
            if collection != stage_collection:
                collection.objects.unlink(obj)
    restore_materials(scene, mv['materials'], stage)

    camera = bpy.data.cameras.new('MV Camera')
    view = bpy.data.objects.new('MV Camera', camera)
    scene.collection.objects.link(view)
    scene.camera = view
    camera.clip_start = mv['near']
    camera.clip_end = mv['far']
    scene.render.resolution_x = mv.get('width', 1920)
    scene.render.resolution_y = mv.get('height', 1080)
    scene.render.resolution_percentage = 100
    # Unity supplies vertical FOV. A horizontal fit with a 36 mm sensor
    # preserves the projection at the requested output aspect.
    camera.sensor_fit = 'HORIZONTAL'
    camera.sensor_width = 36
    camera.sensor_height = camera.sensor_width * scene.render.resolution_y / scene.render.resolution_x
    cuts = set()
    previous_cut = None
    previous_visibility = None
    for shot in mv['shots']:
        frame = frame_at(shot['time'])
        transform(view, shot)
        camera.lens = camera.sensor_height / (2 * tan(radians(shot['fov']) / 2))
        if shot['performer'] != previous_visibility:
            for obj in performers:
                visibility(obj, frame, shot['performer'], animate)
            previous_visibility = shot['performer']
        if animate:
            view.keyframe_insert('location', frame=frame)
            view.keyframe_insert('rotation_quaternion', frame=frame)
            camera.keyframe_insert('lens', frame=frame)
            if shot['cut'] != previous_cut:
                scene.timeline_markers.new(f'MV {shot["cut"] + 1:02d}', frame=frame)
                cuts.add(frame - 1)
                previous_cut = shot['cut']
    if animate:
        set_interpolation(view, 'LINEAR', cuts)
        set_interpolation(camera, 'LINEAR', cuts)
        scene.frame_end = frame_at(mv['shots'][-1]['time'])
        scene.frame_preview_end = scene.frame_end
    light_tracks(scene, mv['lights'], frame_at, animate)

    output_dir = Path(output).resolve().parent
    screens = defaultdict(list)
    for item in mv['screens']:
        screens[item['mesh']].append(item)
    for name, items in screens.items():
        base = stage_objects[name]
        visibility(base, scene.frame_start, False, True)
        for item in items:
            if not item['movie']:
                for index, time in enumerate(item['ranges']):
                    visibility(base, frame_at(time), index % 2 == 0, True)
                continue
            screen = base.copy()
            screen.animation_data_clear()
            stage_collection.objects.link(screen)
            image = movie_material(screen, item, output_dir, fps, frame_at)
            image.filepath = '//Media/' + item['movie']
            visibility(screen, scene.frame_start, False, True)
            visibility(screen, frame_at(item['start']), True, True)
            visibility(screen, frame_at(item['end']), False, True)
    if mv['audio']:
        audio = scene.sequence_editor_create().sequences.new_sound('Live', mv['audio'], channel=1, frame_start=scene.frame_start)
        audio.sound.pack()
        scene.sync_mode = 'AUDIO_SYNC'
    scene.frame_set(scene.frame_start)
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == 'VIEW_3D':
                view = area.spaces.active
                view.region_3d.view_perspective = 'CAMERA'
                view.shading.type = 'MATERIAL'
                view.shading.use_scene_world = True
                view.shading.use_scene_lights = True
    print(f'[PrismBlenderMv] stage={len(stage)} camera={len(mv["shots"])} screens={len(mv["screens"])}')
