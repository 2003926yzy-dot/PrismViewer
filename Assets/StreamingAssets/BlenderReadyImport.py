import bpy
import math
import numpy as np
import os
import sys
from mathutils import Vector

# Blender 3.6 LTS compatibility target. Keep this helper limited to APIs
# available in 3.6 so the same script can also run in newer Blender versions.
if tuple(bpy.app.version[:2]) < (3, 6):
    raise RuntimeError('Blender 3.6 or newer is required (found %s)' % bpy.app.version_string)


def _arg(name, default=None):
    try:
        index = sys.argv.index(name)
        return sys.argv[index + 1]
    except (ValueError, IndexError):
        return default


def _clear_scene():
    bpy.data.batch_remove(ids=list(bpy.data.objects))
    _discard_unused_actions()
    for datablocks in (
        bpy.data.armatures,
        bpy.data.meshes,
        bpy.data.materials,
        bpy.data.images,
        bpy.data.cameras,
        bpy.data.lights,
    ):
        for block in list(datablocks):
            if block.users == 0:
                datablocks.remove(block)


def _discard_unused_actions():
    # FBX import gives even intermediate actions a fake user.
    for action in list(bpy.data.actions):
        if action.users == int(action.use_fake_user):
            bpy.data.actions.remove(action)


def _import_fbx(path, blender_roundtrip=False):
    options = dict(
        filepath=os.path.abspath(path),
        use_anim=True,
        ignore_leaf_bones=False,
        use_prepost_rot=True,
        use_image_search=False,
        use_custom_props=True,
        automatic_bone_orientation=False,
    )
    if not blender_roundtrip:
        # The Unity FBX uses X/Y as its authored bone convention.  Keeping the
        # importer fixed here preserves the raw Unity animation and skinning.
        options.update(
            primary_bone_axis='X',
            secondary_bone_axis='Y',
        )
    # The Blender-written FBX already carries the right axes. Automatic
    # orientation can aim an arm at its twist helpers instead of the forearm.
    bpy.ops.import_scene.fbx(**options)


def _export_fbx(path, entire_scene=False):
    bpy.ops.export_scene.fbx(
        filepath=os.path.abspath(path),
        check_existing=False,
        use_selection=False,
        object_types={'ARMATURE', 'MESH', 'CAMERA', 'LIGHT', 'EMPTY'} if entire_scene else {'ARMATURE', 'MESH'},
        armature_nodetype='ROOT',
        add_leaf_bones=False,
        bake_anim=bool(bpy.data.actions),
        bake_anim_use_all_bones=True,
        bake_anim_use_nla_strips=False,
        bake_anim_use_all_actions=False,
        bake_anim_force_startend_keying=True,
        bake_anim_step=1.0,
        bake_anim_simplify_factor=0.0,
        path_mode='AUTO',
        embed_textures=False,
        use_custom_props=True,
        axis_forward='-Z',
        axis_up='Y',
    )


def _write_curve(action, data_path, index, frames, values):
    curve = action.fcurves.new(
        data_path,
        index=index,
        action_group='Face Bones',
    )
    curve.keyframe_points.add(len(frames))
    coordinates = []
    for frame, value in zip(frames, values):
        coordinates.extend((frame, value))
    curve.keyframe_points.foreach_set('co', coordinates)
    for point in curve.keyframe_points:
        point.interpolation = 'LINEAR'
    curve.update()


def _set_scene_fps(scene, fps):
    scene.render.fps = max(1, int(round(fps)))
    scene.render.fps_base = 1.0


def _is_face_mesh_name(name):
    lower = (name or '').lower()
    keys = (
        'face_close', 'faceline', 'faceop', 'eyebrow', 'eyelash',
        'eyesclera', 'eyepattern', 'mouthline', 'mouth_inner', 'mouth_hole', 'teeth', 'tongue',
        'noseline', 'glass', 'glasses', 'megane', 'goggle',
        'spectacle', 'eyewear', '眼镜', '眼鏡',
    )
    if any(key in lower for key in keys):
        return True
    # bare "eye" hits eye meshes but not "eyelid_body"
    return 'eye' in lower and 'body' not in lower


def _has_armature_modifier(obj):
    return any(
        modifier.type == 'ARMATURE' and modifier.object is not None
        for modifier in getattr(obj, 'modifiers', ())
    )


def _face_landmark_count(armature):
    return sum(armature.data.bones.get(name) is not None
               for name in ('EYE_L', 'EYE_R', 'NOSE', 'CHIN', 'MOUTH'))


def _is_static_face_mesh(obj):
    """True for Unity-baked facial details with no secondary-rig skin."""
    return (
        obj is not None and
        obj.type == 'MESH' and
        _is_face_mesh_name(obj.name) and
        not _has_armature_modifier(obj)
    )


def _evaluated_center(obj):
    depsgraph = bpy.context.evaluated_depsgraph_get()
    evaluated = obj.evaluated_get(depsgraph)
    mesh = evaluated.to_mesh()
    try:
        points = [evaluated.matrix_world @ vertex.co for vertex in mesh.vertices]
        if not points:
            return None
        return sum(points, Vector()) / len(points)
    finally:
        evaluated.to_mesh_clear()


def _snap_face_meshes_to_head(armature):
    """Move detached dual-Head facial control points onto the real face anchor.

    IMPORTANT: do NOT snap to Neck. Neck is upper-chest height and parks the
    face on the character's back (exactly what the user reported). Prefer the
    average of facial landmark bones (NOSE/EYE_*), which already sit on the head
    even when the mesh is 1.3m away.
    """
    if armature is None or armature.type != 'ARMATURE':
        return 0

    def bone_world(arm, name):
        pose_bone = arm.pose.bones.get(name)
        if pose_bone is None:
            return None
        return (arm.matrix_world @ pose_bone.matrix).translation

    bpy.context.view_layer.update()
    landmark_names = (
        'NOSE', 'EYE_L', 'EYE_R', 'EYE_BROW_L', 'EYE_BROW_R', 'CHIN', 'MOUTH',
    )
    landmark_points = []
    landmark_by_name = {}
    for arm in [obj for obj in bpy.context.scene.objects if obj.type == 'ARMATURE']:
        for name in landmark_names:
            point = bone_world(arm, name)
            if point is not None:
                landmark_points.append(point)
                landmark_by_name.setdefault(name, point)

    anchor_name = None
    if landmark_points:
        anchor = sum(landmark_points, Vector()) / len(landmark_points)
        anchor_name = 'face_landmarks(n=%d)' % len(landmark_points)
    else:
        for name in ('Head', 'Head_1', 'face_Head', 'Neck'):
            point = bone_world(armature, name)
            if point is not None:
                anchor = point
                anchor_name = name
                break
        else:
            return 0

    # Neck-only snap is what put the face on the back — refuse it when we have
    # no landmarks and the only bone is Neck below the hairline.
    if anchor_name == 'Neck' and not landmark_points:
        print('[BlenderReady] refuse Neck-only face snap (would park face on back)')
        return 0

    snapped = 0
    for obj in list(bpy.context.scene.objects):
        if obj.type != 'MESH' or not _is_face_mesh_name(obj.name):
            continue
        lower_name = (obj.name or '').lower()
        # Unity has already evaluated these details in the correct face frame.
        # A name-based landmark snap would destroy that geometry again, and is
        # especially harmful for the tongue and glasses whose centers are not
        # themselves the visual attachment point.
        if _is_static_face_mesh(obj) and 'face_close' not in lower_name:
            continue
        # face_close is the broad head shell, not a detached facial control
        # mesh. Its authored position already matches the hair/head volume;
        # snapping its center to the landmark average shifts the whole shell.
        if 'face_close' in lower_name:
            continue
        is_left = '_l' in lower_name or '.l' in lower_name or '-l' in lower_name or ' left' in lower_name
        is_right = '_r' in lower_name or '.r' in lower_name or '-r' in lower_name or ' right' in lower_name
        target_name = None
        if 'mouth' in lower_name or 'teeth' in lower_name or 'tongue' in lower_name:
            target_name = 'MOUTH'
        elif 'nose' in lower_name:
            target_name = 'NOSE'
        elif 'eyebrow' in lower_name:
            if is_left:
                target_name = 'EYE_BROW_L'
            elif is_right:
                target_name = 'EYE_BROW_R'
        elif 'eye' in lower_name or 'eyelash' in lower_name or 'eyepattern' in lower_name:
            if is_left:
                target_name = 'EYE_L'
            elif is_right:
                target_name = 'EYE_R'
        target = landmark_by_name.get(target_name, anchor) if target_name else anchor
        try:
            center = _evaluated_center(obj)
        except Exception as ex:
            print('[BlenderReady] face snap skip %s: %s' % (obj.name, ex))
            continue
        if center is None:
            continue
        # Use the corresponding landmark for side-specific parts. Moving every
        # facial mesh to the average landmark is what previously erased the
        # left/right eye spacing and produced a blank central mask.
        delta = target - center
        if delta.length <= 0.08:
            continue
        # Only correct clearly detached face clouds. Small residuals are left
        # alone so a correct game-style export is not disturbed.
        if delta.length < 0.25:
            continue
        try:
            world = obj.matrix_world.copy()
            world.translation += delta
            obj.matrix_world = world
        except Exception:
            print('[BlenderReady] face transform snap failed %s' % obj.name)
            continue
        snapped += 1
        print('[BlenderReady] snapped face verts %s -> %s delta=%s distWas=%.3f' % (
            obj.name,
            target_name or anchor_name,
            tuple(round(value, 4) for value in delta),
            delta.length,
        ))
    if snapped:
        bpy.context.view_layer.update()
    return snapped


def _export_clean_fbx(fbx_path, active_armature):
    _snap_face_meshes_to_head(active_armature)
    _export_fbx(fbx_path)


def _prepare_blend_actions(actions, frame_offset):
    linear = bpy.types.Keyframe.bl_rna.properties['interpolation'].enum_items['LINEAR'].value
    compacted = 0
    for action in actions:
        for curve in action.fcurves:
            points = curve.keyframe_points
            count = len(points)
            if not count:
                continue

            coordinates = np.empty((count, 2), dtype=np.float32)
            flat = coordinates.reshape(-1)
            if frame_offset:
                for attribute in ('handle_left', 'handle_right', 'co'):
                    points.foreach_get(attribute, flat)
                    coordinates[:, 0] += frame_offset
                    points.foreach_set(attribute, flat)

            if count < 120 or curve.modifiers or curve.extrapolation != 'CONSTANT':
                continue
            if not frame_offset:
                points.foreach_get('co', flat)

            start = round(float(coordinates[0, 0]))
            end = start + count - 1
            if not np.array_equal(coordinates[:, 0], np.arange(start, end + 1, dtype=np.float32)):
                continue
            interpolation = np.empty(count, dtype=np.int32)
            points.foreach_get('interpolation', interpolation)
            if not np.all(interpolation == linear):
                continue

            # Compact only linear curves already baked at every integer frame.
            # Samples preserve their values and linear interpolation between frames.
            value = float(coordinates[0, 1])
            if np.all(coordinates[:, 1] == value):
                points.clear()
                points.insert(start, value).interpolation = 'LINEAR'
                points.insert(end, value).interpolation = 'LINEAR'
            else:
                curve.convert_to_samples(start, end + 1)
            compacted += 1
    print('[BlenderReady] compacted dense curves: %d' % compacted)


def _set_opening_preview_pose(scene):
    # Show a readable face when an exported Live starts with a long eye closure.
    # The playhead is saved independently of the animation range and curves.
    face = scene.objects.get('face_close')
    keys = face.data.shape_keys if face is not None and face.type == 'MESH' else None
    if keys is None or keys.animation_data is None or keys.animation_data.action is None:
        return

    eyelids = {}
    for key in keys.key_blocks:
        channel = key.name.rsplit('.', 1)[-1].lower()
        if channel in ('eye_l_close', 'eye_r_close', 'eye_l_smile', 'eye_r_smile'):
            eyelids[channel] = keys.animation_data.action.fcurves.find(key.path_from_id('value'))
    left = eyelids.get('eye_l_close')
    right = eyelids.get('eye_r_close')
    if left is None or right is None or min(left.evaluate(scene.frame_start), right.evaluate(scene.frame_start)) < .95:
        return

    curves = [curve for curve in eyelids.values() if curve is not None]
    for frame in range(scene.frame_start + 1, scene.frame_end + 1):
        if all(abs(curve.evaluate(frame)) <= .001 for curve in curves):
            scene.frame_set(frame)
            print('[BlenderReady] opening preview saved at eyes-open frame %d' % frame)
            return


def _compact_bone_display(rig):
    bones = rig.data.bones
    hips = bones.get('Hips')
    head = bones.get('Head')
    if hips is None or head is None:
        return
    torso_length = (head.head_local - hips.head_local).length
    handle_length = torso_length * 0.10
    wrappers = {'Body', 'HeadParts', 'Hair', 'MODEL_00', 'root', 'face_boneGp', 'hair_boneGp'}
    lengths = {}
    for bone in bones:
        if any(child.use_connect for child in bone.children):
            continue
        if bone == head:
            limit = torso_length * 0.25
        elif (bone.name in wrappers or not bone.children or
              (bone.name.startswith('M_Head_') and bone.name.endswith('_fbx'))):
            limit = handle_length
        else:
            continue
        if bone.length > limit:
            lengths[bone.name] = limit
    if not lengths:
        return

    # Blender places bone-parented objects at the tail. Preserve their
    # attachment relative to the bone by compensating the parent inverse.
    bpy.context.view_layer.update()
    attachments = [(obj, obj.matrix_world.copy()) for obj in bpy.context.scene.objects
                   if obj.parent == rig and obj.parent_type == 'BONE' and obj.parent_bone in lengths]
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='EDIT')
    for name, length in lengths.items():
        rig.data.edit_bones[name].length = length
    bpy.ops.object.mode_set(mode='OBJECT')
    bpy.context.view_layer.update()
    for obj, world in attachments:
        basis_inv = obj.matrix_basis.inverted()
        parent_world = obj.matrix_world @ basis_inv @ obj.matrix_parent_inverse.inverted()
        obj.matrix_parent_inverse = parent_world.inverted() @ world @ basis_inv
    print('[BlenderReady] shortened %d display bones' % len(lengths))


def _save_blend_from_final_fbx(fbx_path, blend_path, source_fps, material_path):
    """Save the final Blender-readable FBX back to a native Blender file.

    The face merge must export an intermediate FBX, but importing that
    intermediate with the Unity axis convention makes the temporary Blender
    armature display on Y. The final FBX has Blender's bone axes. Preserve
    those axes on import, then compact display lengths and animation curves.
    """
    _clear_scene()
    _import_fbx(fbx_path, blender_roundtrip=True)
    scene = bpy.context.scene
    armatures = [obj for obj in scene.objects if obj.type == 'ARMATURE']
    if not armatures:
        raise RuntimeError('No armature in final Blender FBX')
    actions = list(bpy.data.actions)
    assigned = []
    for armature in armatures:
        action = armature.animation_data.action if armature.animation_data else None
        if action is None and actions:
            matching = [a for a in actions if a.name.startswith(armature.name + '|')]
            action = max(matching or actions, key=lambda a: len(a.fcurves))
            armature.animation_data_create()
            armature.animation_data.action = action
        if action is not None:
            action.use_fake_user = True
            assigned.append(action)
    frame_offset = 0
    if assigned:
        imported_start = max(1, int(math.floor(min(a.frame_range[0] for a in assigned))))
        imported_end = int(math.ceil(max(a.frame_range[1] for a in assigned)))
        # Blender's FBX exporter writes a one-frame import offset for baked
        # actions.  Keep the deliverable on the same 1..N timeline as the
        # Unity bake, including the first/last sample, without changing the
        # spacing or values of any keyframe.
        frame_offset = 1 - imported_start
        scene.frame_start = 1
        scene.frame_end = max(
            scene.frame_start + 1,
            imported_end + frame_offset,
        )
    else:
        scene.frame_start = 1
        scene.frame_end = 1
    scene.frame_preview_start = scene.frame_start
    scene.frame_preview_end = scene.frame_end
    _discard_unused_actions()
    _prepare_blend_actions(bpy.data.actions, frame_offset)
    _set_scene_fps(scene, source_fps)
    scene.frame_set(scene.frame_start)
    _set_opening_preview_pose(scene)
    main_rig = max(armatures, key=lambda obj: len(obj.data.bones))
    _compact_bone_display(main_rig)
    main_rig.data.display_type = 'STICK'
    main_rig.hide_set(True)
    bpy.context.view_layer.objects.active = None
    if material_path:
        sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
        from PrismBlenderMaterials import restore_materials
        restore_materials(scene, material_path)
    mv_manifest = _arg('--mv-scene')
    if mv_manifest:
        from PrismBlenderMv import assemble_mv
        assemble_mv(scene, mv_manifest, blend_path, _import_fbx)
        _export_fbx(fbx_path, entire_scene=True)
    bpy.ops.file.pack_all()
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(blend_path), compress=True, relative_remap=not mv_manifest)
    print('[BlenderReady] saved native-axis blend from final FBX: %s' % blend_path)


def _attach_static_face_surfaces(main_rig, head_name):
    """Make static face_close follow the body Head bone after export.

    face_close is intentionally emitted without skin clusters by the Unity
    runtime exporter. It still must follow Head during animation; leaving it
    as a scene-level static mesh makes the head shell float when the pose turns.
    """
    if main_rig is None or not head_name:
        return 0
    attached = 0
    for obj in list(bpy.context.scene.objects):
        if not _is_static_face_mesh(obj):
            continue
        bpy.context.view_layer.update()
        world = obj.matrix_world.copy()
        # The FBX importer can leave object-level location/rotation/scale
        # curves on face_close. Those curves win over a one-frame assignment
        # below and restore the original 0.01 scale during depsgraph updates.
        # face_close is a static surface that follows Head through parenting,
        # so its own transform animation must not survive the merge.
        obj.animation_data_clear()
        obj.parent = main_rig
        obj.parent_type = 'BONE'
        obj.parent_bone = head_name
        bpy.context.view_layer.update()
        # Preserve the full world transform, including the imported unit scale.
        obj.matrix_world = world
        attached += 1
        print('[BlenderReady] attached static face surface %s to %s/%s' % (
            obj.name, main_rig.name, head_name))
    return attached


def _merge_face_pass(source_fbx, output_fbx, source_fps):
    """Merge the cleaned facial armature into body Head and rebake its world pose."""
    _clear_scene()
    _import_fbx(source_fbx)
    scene = bpy.context.scene
    armatures = [obj for obj in scene.objects if obj.type == 'ARMATURE']
    if not armatures:
        raise RuntimeError('No armature in cleaned FBX')

    main_rig = max(armatures, key=lambda obj: len(obj.data.bones))
    head_name = (
        'Head' if main_rig.data.bones.get('Head')
        else 'Head_1' if main_rig.data.bones.get('Head_1')
        else 'Neck'
    )
    candidates = [obj for obj in armatures if obj != main_rig and _face_landmark_count(obj)]
    face_rig = max(candidates, key=_face_landmark_count, default=None)
    if face_rig is None or not head_name:
        actions = [
            obj.animation_data.action for obj in armatures
            if obj.animation_data and obj.animation_data.action
        ]
        if actions:
            scene.frame_start = max(1, int(math.floor(min(a.frame_range[0] for a in actions))))
            scene.frame_end = int(math.ceil(max(a.frame_range[1] for a in actions)))
        _set_scene_fps(scene, source_fps)
        scene.frame_set(scene.frame_start)
        _attach_static_face_surfaces(main_rig, head_name)
        _export_clean_fbx(output_fbx, main_rig)
        print('[BlenderReady] no separate face rig; kept one-pass result')
        return

    main_action = main_rig.animation_data.action if main_rig.animation_data else None
    face_action = face_rig.animation_data.action if face_rig.animation_data else None
    face_meshes = [
        obj for obj in scene.objects
        if obj.type == 'MESH' and any(
            modifier.type == 'ARMATURE' and modifier.object == face_rig
            for modifier in obj.modifiers
        )
    ]
    face_names = [bone.name for bone in face_rig.data.bones]
    parent_names = {
        bone.name: (bone.parent.name if bone.parent else None)
        for bone in face_rig.data.bones
    }
    ordered_names = sorted(
        face_names,
        key=lambda name: len(face_rig.data.bones[name].parent_recursive),
    )

    if main_action is None or face_action is None:
        # Static exports still need the facial armature joined under body Head.
        # Preserve object/rest matrices while changing only the hierarchy.
        scene.frame_set(scene.frame_start)
        bpy.context.view_layer.update()
        mesh_worlds = {mesh: mesh.matrix_world.copy() for mesh in face_meshes}
        bpy.ops.object.select_all(action='DESELECT')
        main_rig.select_set(True)
        face_rig.select_set(True)
        bpy.context.view_layer.objects.active = main_rig
        bpy.ops.object.join()
        for mesh in face_meshes:
            mesh.parent = main_rig
            mesh.parent_type = 'OBJECT'
            mesh.matrix_world = mesh_worlds[mesh]
            for modifier in mesh.modifiers:
                if modifier.type == 'ARMATURE' and modifier.object is None:
                    modifier.object = main_rig
        bpy.context.view_layer.objects.active = main_rig
        bpy.ops.object.mode_set(mode='EDIT')
        edit_bones = main_rig.data.edit_bones
        head = edit_bones.get(head_name)
        for name in ordered_names:
            bone = edit_bones.get(name)
            if bone is None:
                continue
            parent_name = parent_names[name]
            bone.parent = edit_bones.get(parent_name) if parent_name else head
            bone.use_connect = False
        bpy.ops.object.mode_set(mode='OBJECT')
        scene.frame_start = 1
        scene.frame_end = 1
        scene.frame_preview_start = 1
        scene.frame_preview_end = 1
        scene.frame_set(1)
        _set_scene_fps(scene, source_fps)
        _attach_static_face_surfaces(main_rig, head_name)
        _export_clean_fbx(output_fbx, main_rig)
        print('[BlenderReady] merged static face rig: bones=%d meshes=%d' % (
            len(face_names), len(face_meshes)))
        return

    source_start = max(
        1,
        int(math.floor(min(main_action.frame_range[0], face_action.frame_range[0]))),
    )
    source_end = int(math.ceil(max(main_action.frame_range[1], face_action.frame_range[1])))
    samples = {name: [] for name in face_names}

    for frame in range(source_start, source_end + 1):
        scene.frame_set(frame)
        bpy.context.view_layer.update()
        for name in face_names:
            samples[name].append(
                face_rig.matrix_world @ face_rig.pose.bones[name].matrix)

    scene.frame_set(source_start)
    bpy.context.view_layer.update()
    mesh_worlds = {mesh: mesh.matrix_world.copy() for mesh in face_meshes}

    output_frames = list(range(1, source_end - source_start + 2))
    frame_offset = 1 - source_start
    for curve in main_action.fcurves:
        for point in curve.keyframe_points:
            point.co.x += frame_offset
            point.handle_left.x += frame_offset
            point.handle_right.x += frame_offset

    bpy.ops.object.select_all(action='DESELECT')
    main_rig.select_set(True)
    face_rig.select_set(True)
    bpy.context.view_layer.objects.active = main_rig
    bpy.ops.object.join()

    for mesh in face_meshes:
        mesh.parent = main_rig
        mesh.parent_type = 'OBJECT'
        mesh.matrix_world = mesh_worlds[mesh]
        for modifier in mesh.modifiers:
            if modifier.type == 'ARMATURE' and modifier.object is None:
                modifier.object = main_rig

    bpy.context.view_layer.objects.active = main_rig
    bpy.ops.object.mode_set(mode='EDIT')
    edit_bones = main_rig.data.edit_bones
    head = edit_bones.get(head_name)
    for name in ordered_names:
        bone = edit_bones[name]
        parent_name = parent_names[name]
        bone.parent = edit_bones[parent_name] if parent_name else head
        bone.use_connect = False
    bpy.ops.object.mode_set(mode='OBJECT')

    face_paths = tuple('pose.bones["%s"]' % name for name in face_names)
    for curve in list(main_action.fcurves):
        if curve.data_path.startswith(face_paths):
            main_action.fcurves.remove(curve)
    for name in face_names:
        main_rig.pose.bones[name].rotation_mode = 'QUATERNION'

    baked = {
        name: {'location': [], 'rotation_quaternion': [], 'scale': []}
        for name in face_names
    }
    previous_rotations = {}
    for sample_index, frame in enumerate(output_frames):
        scene.frame_set(frame)
        bpy.context.view_layer.update()
        main_inverse = main_rig.matrix_world.inverted()
        for name in ordered_names:
            pose_bone = main_rig.pose.bones[name]
            pose_bone.matrix = main_inverse @ samples[name][sample_index]
            location = pose_bone.location.copy()
            rotation = pose_bone.rotation_quaternion.copy()
            previous = previous_rotations.get(name)
            if previous is not None and rotation.dot(previous) < 0.0:
                rotation.negate()
            previous_rotations[name] = rotation.copy()
            baked[name]['location'].append(location)
            baked[name]['rotation_quaternion'].append(rotation)
            baked[name]['scale'].append(pose_bone.scale.copy())

    for name in face_names:
        base = 'pose.bones["%s"].' % name
        for index in range(3):
            _write_curve(
                main_action, base + 'location', index, output_frames,
                [value[index] for value in baked[name]['location']],
            )
        for index in range(4):
            _write_curve(
                main_action, base + 'rotation_quaternion', index, output_frames,
                [value[index] for value in baked[name]['rotation_quaternion']],
            )
        for index in range(3):
            _write_curve(
                main_action, base + 'scale', index, output_frames,
                [value[index] for value in baked[name]['scale']],
            )

    scene.frame_start = output_frames[0]
    scene.frame_end = output_frames[-1]
    scene.frame_preview_start = output_frames[0]
    scene.frame_preview_end = output_frames[-1]
    _set_scene_fps(scene, source_fps)
    scene.frame_set(output_frames[0])
    bpy.context.view_layer.update()
    main_action.use_fake_user = True
    _attach_static_face_surfaces(main_rig, head_name)
    _export_clean_fbx(output_fbx, main_rig)
    print('[BlenderReady] merged face into %s/%s: bones=%d meshes=%d frames=%d-%d' % (
        main_rig.name,
        head_name,
        len(face_names),
        len(face_meshes),
        output_frames[0],
        output_frames[-1],
    ))


def main():
    source_fbx = os.path.abspath(_arg('--fbx'))
    if not source_fbx or not os.path.isfile(source_fbx):
        raise RuntimeError('FBX not found: %s' % source_fbx)
    blend_path = os.path.abspath(
        _arg('--blend') or os.path.splitext(source_fbx)[0] + '_BlenderReady.blend')
    output_fbx = os.path.abspath(
        _arg('--fbx-out') or os.path.splitext(source_fbx)[0] + '_BlenderReady.fbx')
    action_hint = _arg('--action')
    material_path = _arg('--materials')

    _clear_scene()
    _import_fbx(source_fbx)
    source_fps = max(
        1,
        int(round(bpy.context.scene.render.fps / bpy.context.scene.render.fps_base)),
    )
    armatures = [obj for obj in bpy.context.scene.objects if obj.type == 'ARMATURE']
    if not armatures:
        raise RuntimeError('No armature imported from FBX')
    actions = list(bpy.data.actions)

    def pick_action(target):
        exact = [a for a in actions if action_hint and a.name == action_hint]
        if exact:
            return max(exact, key=lambda a: len(a.fcurves))
        matching = [a for a in actions if a.name.startswith(target.name + '|')]
        if matching:
            return max(matching, key=lambda a: len(a.fcurves))
        default = [a for a in actions if 'default take' in a.name.lower()]
        return max(default or actions, key=lambda a: len(a.fcurves))

    scene = bpy.context.scene
    assigned = []
    if actions:
        for armature in armatures:
            action = pick_action(armature)
            armature.animation_data_create()
            armature.animation_data.action = action
            action.use_fake_user = True
            assigned.append(action)
        scene.frame_start = max(1, int(math.floor(min(a.frame_range[0] for a in assigned))))
        scene.frame_end = max(
            scene.frame_start + 1,
            int(math.ceil(max(a.frame_range[1] for a in assigned))),
        )
    else:
        # A model exported without an active clip is still a valid static FBX.
        # Previously this raised before replacing the final file, allowing a
        # stale animated FBX from an earlier run to masquerade as new output.
        scene.frame_start = 1
        scene.frame_end = 1
    scene.frame_preview_start = scene.frame_start
    scene.frame_preview_end = scene.frame_end
    _set_scene_fps(scene, source_fps)
    scene.frame_set(scene.frame_start)

    main_rig = max(armatures, key=lambda obj: len(obj.data.bones))
    if len(armatures) == 1:
        _attach_static_face_surfaces(main_rig, 'Head')
        _export_fbx(output_fbx)
        _save_blend_from_final_fbx(output_fbx, blend_path, source_fps, material_path)
        print('[BlenderReady] final FBX=%s blend=%s' % (output_fbx, blend_path))
        return

    head = main_rig.pose.bones.get('Head') or main_rig.pose.bones.get('Neck')
    if head:
        bpy.context.view_layer.update()
        anchor_world = (main_rig.matrix_world @ head.matrix).translation

        def evaluated_center(obj):
            depsgraph = bpy.context.evaluated_depsgraph_get()
            evaluated = obj.evaluated_get(depsgraph)
            mesh = evaluated.to_mesh()
            try:
                points = [evaluated.matrix_world @ vertex.co for vertex in mesh.vertices]
                return sum(points, Vector()) / len(points)
            finally:
                evaluated.to_mesh_clear()

        def is_face_mesh_name(name):
            return _is_face_mesh_name(name)

        for secondary in armatures:
            if secondary == main_rig or not _face_landmark_count(secondary):
                continue
            meshes = [
                obj for obj in scene.objects
                if obj.type == 'MESH' and any(
                    modifier.type == 'ARMATURE' and modifier.object == secondary
                    for modifier in obj.modifiers
                )
            ]
            target = next(
                (obj for obj in meshes if obj.name.lower() in ('faceline', 'face_close')
                 or 'face_close' in obj.name.lower()),
                meshes[0] if meshes else None,
            )
            if target is None:
                continue
            # Align secondary face armature using landmark bones on that rig
            # when possible; falling back to mesh center vs body Head/Head_1.
            target_world = evaluated_center(target)
            body_head = (
                main_rig.pose.bones.get('Head')
                or main_rig.pose.bones.get('Head_1')
                or head
            )
            anchor_world = (main_rig.matrix_world @ body_head.matrix).translation
            # Prefer face landmarks on the secondary rig — they are already correct.
            landmark_points = []
            for name in ('NOSE', 'EYE_L', 'EYE_R', 'EYE_BROW_L', 'EYE_BROW_R'):
                bone = secondary.pose.bones.get(name)
                if bone is not None:
                    landmark_points.append(
                        (secondary.matrix_world @ bone.matrix).translation)
            if landmark_points:
                # Mesh is wrong; landmarks are right. Move secondary so mesh
                # center rides with the armature toward... actually mesh is
                # parented to secondary, moving secondary moves mesh object
                # matrix but not skinned eval the same way. Still shift so
                # later vert snap has less work; primary fix is vert snap.
                pass
            delta = anchor_world - target_world
            if delta.length <= 0.05:
                continue
            # Do not apply Neck-sized object shifts here; vert snap handles it.
            if body_head.name == 'Neck' and delta.length > 0.5:
                print('[BlenderReady] skip coarse secondary align onto Neck delta=%s' % (
                    tuple(round(value, 4) for value in delta),
                ))
                continue
            secondary_world = secondary.matrix_world.copy()
            secondary_world.translation += delta
            secondary.matrix_world = secondary_world
            for mesh in meshes:
                mesh_world = mesh.matrix_world.copy()
                mesh_world.translation += delta
                mesh.matrix_world = mesh_world
            print('[BlenderReady] aligned face pass: %s delta=%s' % (
                secondary.name,
                tuple(round(value, 4) for value in delta),
            ))

        # Hard snap control points onto face landmarks (not Neck).
        _snap_face_meshes_to_head(main_rig)

    bpy.ops.object.select_all(action='DESELECT')
    main_rig.select_set(True)
    bpy.context.view_layer.objects.active = main_rig
    intermediate_fbx = output_fbx + '.facepass.tmp.fbx'
    try:
        _export_fbx(intermediate_fbx)
        _merge_face_pass(intermediate_fbx, output_fbx, source_fps)
        # Use the same merged FBX and authored axes for the native file.
        _save_blend_from_final_fbx(output_fbx, blend_path, source_fps, material_path)
    finally:
        if os.path.isfile(intermediate_fbx):
            os.remove(intermediate_fbx)

    print('[BlenderReady] final FBX=%s blend=%s' % (output_fbx, blend_path))


if __name__ == '__main__':
    main()
