# This script is licensed as public domain.

bl_info = {
    "name": "Export Inter-Quake Model + Morph Data (.iqm/.iqe)",
    "author": "Lee Salzman",
    "version": (2026, 12, 23),
    "blender": (4, 1, 0),
    "location": "File > Export > Inter-Quake Model",
    "description": "Export to Inter-Quake Model format and optional raw morph intermediates",
    "warning": "",
    "wiki_url": "",
    "tracker_url": "",
    "category": "Import-Export",
}

import json, hashlib, tempfile
from pathlib import Path
from contextlib import contextmanager, nullcontext
import math
import os
import struct

import bpy
import bpy_extras.io_utils
import mathutils

IQM_POSITION = 0
IQM_TEXCOORD = 1
IQM_NORMAL = 2
IQM_TANGENT = 3
IQM_BLENDINDEXES = 4
IQM_BLENDWEIGHTS = 5
IQM_COLOR = 6
IQM_CUSTOM = 0x10

IQM_BYTE = 0
IQM_UBYTE = 1
IQM_SHORT = 2
IQM_USHORT = 3
IQM_INT = 4
IQM_UINT = 5
IQM_HALF = 6
IQM_FLOAT = 7
IQM_DOUBLE = 8

IQM_LOOP = 1

IQM_HEADER = struct.Struct("<16s27I")
IQM_MESH = struct.Struct("<6I")
IQM_TRIANGLE = struct.Struct("<3I")
IQM_JOINT = struct.Struct("<Ii10f")
IQM_POSE = struct.Struct("<iI20f")
IQM_ANIMATION = struct.Struct("<3IfI")
IQM_VERTEXARRAY = struct.Struct("<5I")
IQM_BOUNDS = struct.Struct("<8f")

MAXVCACHE = 32
MAX_MORPHS = 128


class Vertex:
    def __init__(self, index, source_vertex_index, coord, normal, uv, weights, color):
        self.index = index
        self.source_vertex_index = source_vertex_index
        self.coord = coord
        self.normal = normal
        self.uv = uv
        self.weights = weights
        self.color = color

    def normalizeWeights(self):
        # renormalizes all weights such that they add up to 255
        # the list is chopped/padded to exactly 4 weights if necessary
        if not self.weights:
            self.weights = [(0, 0), (0, 0), (0, 0), (0, 0)]
            return
        self.weights.sort(key=lambda weight: weight[0], reverse=True)
        if len(self.weights) > 4:
            del self.weights[4:]
        totalweight = sum([weight for (weight, bone) in self.weights])
        if totalweight > 0:
            self.weights = [
                (int(round(weight * 255.0 / totalweight)), bone)
                for (weight, bone) in self.weights
            ]
            while len(self.weights) > 1 and self.weights[-1][0] <= 0:
                self.weights.pop()
        else:
            totalweight = len(self.weights)
            self.weights = [
                (int(round(255.0 / totalweight)), bone)
                for (weight, bone) in self.weights
            ]
        totalweight = sum([weight for (weight, bone) in self.weights])
        while totalweight != 255:
            for i, (weight, bone) in enumerate(self.weights):
                if totalweight > 255 and weight > 0:
                    self.weights[i] = (weight - 1, bone)
                    totalweight -= 1
                elif totalweight < 255 and weight < 255:
                    self.weights[i] = (weight + 1, bone)
                    totalweight += 1
        while len(self.weights) < 4:
            self.weights.append((0, self.weights[-1][1]))

    def calcScore(self):
        if self.uses:
            self.score = 2.0 * pow(len(self.uses), -0.5)
            if self.cacherank >= 3:
                self.score += pow(1.0 - float(self.cacherank - 3) / MAXVCACHE, 1.5)
            elif self.cacherank >= 0:
                self.score += 0.75
        else:
            self.score = -1.0

    def neighborKey(self, other):
        if self.coord < other.coord:
            return (
                self.coord.x,
                self.coord.y,
                self.coord.z,
                other.coord.x,
                other.coord.y,
                other.coord.z,
                tuple(self.weights),
                tuple(other.weights),
            )
        else:
            return (
                other.coord.x,
                other.coord.y,
                other.coord.z,
                self.coord.x,
                self.coord.y,
                self.coord.z,
                tuple(other.weights),
                tuple(self.weights),
            )

    def __hash__(self):
        return self.index

    def __eq__(self, v):
        return (
            self.coord == v.coord
            and self.normal == v.normal
            and self.uv == v.uv
            and self.weights == v.weights
            and self.color == v.color
        )


class Mesh:
    def __init__(self, name, material, verts, source_obj=None, coordmatrix=None):
        self.name = name
        self.material = material
        self.verts = [None for v in verts]
        self.vertmap = {}
        self.tris = []
        self.source_obj = source_obj
        self.coordmatrix = coordmatrix

    def calcTangents(self):
        # See "Tangent Space Calculation" at http://www.terathon.com/code/tangent.html
        for v in self.verts:
            v.tangent = mathutils.Vector((0.0, 0.0, 0.0))
            v.bitangent = mathutils.Vector((0.0, 0.0, 0.0))
        for v0, v1, v2 in self.tris:
            dco1 = v1.coord - v0.coord
            dco2 = v2.coord - v0.coord
            duv1 = v1.uv - v0.uv
            duv2 = v2.uv - v0.uv
            tangent = dco2 * duv1.y - dco1 * duv2.y
            bitangent = dco2 * duv1.x - dco1 * duv2.x
            if dco2.cross(dco1).dot(bitangent.cross(tangent)) < 0:
                tangent.negate()
                bitangent.negate()
            v0.tangent += tangent
            v1.tangent += tangent
            v2.tangent += tangent
            v0.bitangent += bitangent
            v1.bitangent += bitangent
            v2.bitangent += bitangent
        for v in self.verts:
            v.tangent = v.tangent - v.normal * v.tangent.dot(v.normal)
            v.tangent.normalize()
            if v.normal.cross(v.tangent).dot(v.bitangent) < 0:
                v.bitangent = -1.0
            else:
                v.bitangent = 1.0

    def optimize(self):
        # Linear-speed vertex cache optimization algorithm by Tom Forsyth
        for v in self.verts:
            if v:
                v.index = -1
                v.uses = []
                v.cacherank = -1
        for i, (v0, v1, v2) in enumerate(self.tris):
            v0.uses.append(i)
            v1.uses.append(i)
            v2.uses.append(i)
        for v in self.verts:
            if v:
                v.calcScore()

        besttri = -1
        bestscore = -42.0
        scores = []
        for i, (v0, v1, v2) in enumerate(self.tris):
            scores.append(v0.score + v1.score + v2.score)
            if scores[i] > bestscore:
                besttri = i
                bestscore = scores[i]

        vertloads = 0  # debug info
        vertschedule = []
        trischedule = []
        vcache = []
        while besttri >= 0:
            tri = self.tris[besttri]
            scores[besttri] = -666.0
            trischedule.append(tri)
            for v in tri:
                if v.cacherank < 0:  # debug info
                    vertloads += 1  # debug info
                if v.index < 0:
                    v.index = len(vertschedule)
                    vertschedule.append(v)
                v.uses.remove(besttri)
                v.cacherank = -1
                v.score = -1.0
            vcache = [v for v in tri if v.uses] + [
                v for v in vcache if v.cacherank >= 0
            ]
            for i, v in enumerate(vcache):
                v.cacherank = i
                v.calcScore()

            besttri = -1
            bestscore = -42.0
            for v in vcache:
                for i in v.uses:
                    v0, v1, v2 = self.tris[i]
                    scores[i] = v0.score + v1.score + v2.score
                    if scores[i] > bestscore:
                        besttri = i
                        bestscore = scores[i]
            while len(vcache) > MAXVCACHE:
                vcache.pop().cacherank = -1
            if besttri < 0:
                for i, score in enumerate(scores):
                    if score > bestscore:
                        besttri = i
                        bestscore = score

        print(
            "%s: %d verts optimized to %d/%d loads for %d entry LRU cache"
            % (self.name, len(self.verts), vertloads, len(vertschedule), MAXVCACHE)
        )
        # print('%s: %d verts scheduled to %d' % (self.name, len(self.verts), len(vertschedule)))
        self.verts = vertschedule
        # print('%s: %d tris scheduled to %d' % (self.name, len(self.tris), len(trischedule)))
        self.tris = trischedule

    def meshData(self, iqm):
        return [
            iqm.addText(self.name),
            iqm.addText(self.material),
            self.firstvert,
            len(self.verts),
            self.firsttri,
            len(self.tris),
        ]


class Bone:
    def __init__(self, name, origname, index, parent, matrix):
        self.name = name
        self.origname = origname
        self.index = index
        self.parent = parent
        self.matrix = matrix
        self.localmatrix = matrix
        if self.parent:
            self.localmatrix = parent.matrix.inverted_safe() @ self.localmatrix
        self.numchannels = 0
        self.channelmask = 0
        self.channeloffsets = [
            1.0e10,
            1.0e10,
            1.0e10,
            1.0e10,
            1.0e10,
            1.0e10,
            1.0e10,
            1.0e10,
            1.0e10,
            1.0e10,
        ]
        self.channelscales = [
            -1.0e10,
            -1.0e10,
            -1.0e10,
            -1.0e10,
            -1.0e10,
            -1.0e10,
            -1.0e10,
            -1.0e10,
            -1.0e10,
            -1.0e10,
        ]

    def jointData(self, iqm):
        if self.parent:
            parent = self.parent.index
        else:
            parent = -1
        pos = self.localmatrix.to_translation()
        orient = self.localmatrix.to_quaternion()
        orient.normalize()
        if orient.w > 0:
            orient.negate()
        scale = self.localmatrix.to_scale()
        scale.x = round(scale.x * 0x10000) / 0x10000
        scale.y = round(scale.y * 0x10000) / 0x10000
        scale.z = round(scale.z * 0x10000) / 0x10000
        return [
            iqm.addText(self.name),
            parent,
            pos.x,
            pos.y,
            pos.z,
            orient.x,
            orient.y,
            orient.z,
            orient.w,
            scale.x,
            scale.y,
            scale.z,
        ]

    def poseData(self, iqm):
        if self.parent:
            parent = self.parent.index
        else:
            parent = -1
        return [parent, self.channelmask] + self.channeloffsets + self.channelscales

    def calcChannelMask(self):
        for i in range(0, 10):
            self.channelscales[i] -= self.channeloffsets[i]
            if self.channelscales[i] >= 1.0e-10:
                self.numchannels += 1
                self.channelmask |= 1 << i
                self.channelscales[i] /= 0xFFFF
            else:
                self.channelscales[i] = 0.0
        return self.numchannels


class Animation:
    def __init__(self, name, frames, fps=0.0, flags=0):
        self.name = name
        self.frames = frames
        self.fps = fps
        self.flags = flags

    def calcFrameLimits(self, bones):
        for frame in self.frames:
            for i, bone in enumerate(bones):
                loc, quat, scale, mat = frame[i]
                bone.channeloffsets[0] = min(bone.channeloffsets[0], loc.x)
                bone.channeloffsets[1] = min(bone.channeloffsets[1], loc.y)
                bone.channeloffsets[2] = min(bone.channeloffsets[2], loc.z)
                bone.channeloffsets[3] = min(bone.channeloffsets[3], quat.x)
                bone.channeloffsets[4] = min(bone.channeloffsets[4], quat.y)
                bone.channeloffsets[5] = min(bone.channeloffsets[5], quat.z)
                bone.channeloffsets[6] = min(bone.channeloffsets[6], quat.w)
                bone.channeloffsets[7] = min(bone.channeloffsets[7], scale.x)
                bone.channeloffsets[8] = min(bone.channeloffsets[8], scale.y)
                bone.channeloffsets[9] = min(bone.channeloffsets[9], scale.z)
                bone.channelscales[0] = max(bone.channelscales[0], loc.x)
                bone.channelscales[1] = max(bone.channelscales[1], loc.y)
                bone.channelscales[2] = max(bone.channelscales[2], loc.z)
                bone.channelscales[3] = max(bone.channelscales[3], quat.x)
                bone.channelscales[4] = max(bone.channelscales[4], quat.y)
                bone.channelscales[5] = max(bone.channelscales[5], quat.z)
                bone.channelscales[6] = max(bone.channelscales[6], quat.w)
                bone.channelscales[7] = max(bone.channelscales[7], scale.x)
                bone.channelscales[8] = max(bone.channelscales[8], scale.y)
                bone.channelscales[9] = max(bone.channelscales[9], scale.z)

    def animData(self, iqm):
        return [
            iqm.addText(self.name),
            self.firstframe,
            len(self.frames),
            self.fps,
            self.flags,
        ]

    def frameData(self, bones):
        data = b""
        for frame in self.frames:
            for i, bone in enumerate(bones):
                loc, quat, scale, mat = frame[i]
                if (bone.channelmask & 0x7F) == 0x7F:
                    lx = int(
                        round((loc.x - bone.channeloffsets[0]) / bone.channelscales[0])
                    )
                    ly = int(
                        round((loc.y - bone.channeloffsets[1]) / bone.channelscales[1])
                    )
                    lz = int(
                        round((loc.z - bone.channeloffsets[2]) / bone.channelscales[2])
                    )
                    qx = int(
                        round((quat.x - bone.channeloffsets[3]) / bone.channelscales[3])
                    )
                    qy = int(
                        round((quat.y - bone.channeloffsets[4]) / bone.channelscales[4])
                    )
                    qz = int(
                        round((quat.z - bone.channeloffsets[5]) / bone.channelscales[5])
                    )
                    qw = int(
                        round((quat.w - bone.channeloffsets[6]) / bone.channelscales[6])
                    )
                    data += struct.pack("<7H", lx, ly, lz, qx, qy, qz, qw)
                else:
                    if bone.channelmask & 1:
                        data += struct.pack(
                            "<H",
                            int(
                                round(
                                    (loc.x - bone.channeloffsets[0])
                                    / bone.channelscales[0]
                                )
                            ),
                        )
                    if bone.channelmask & 2:
                        data += struct.pack(
                            "<H",
                            int(
                                round(
                                    (loc.y - bone.channeloffsets[1])
                                    / bone.channelscales[1]
                                )
                            ),
                        )
                    if bone.channelmask & 4:
                        data += struct.pack(
                            "<H",
                            int(
                                round(
                                    (loc.z - bone.channeloffsets[2])
                                    / bone.channelscales[2]
                                )
                            ),
                        )
                    if bone.channelmask & 8:
                        data += struct.pack(
                            "<H",
                            int(
                                round(
                                    (quat.x - bone.channeloffsets[3])
                                    / bone.channelscales[3]
                                )
                            ),
                        )
                    if bone.channelmask & 16:
                        data += struct.pack(
                            "<H",
                            int(
                                round(
                                    (quat.y - bone.channeloffsets[4])
                                    / bone.channelscales[4]
                                )
                            ),
                        )
                    if bone.channelmask & 32:
                        data += struct.pack(
                            "<H",
                            int(
                                round(
                                    (quat.z - bone.channeloffsets[5])
                                    / bone.channelscales[5]
                                )
                            ),
                        )
                    if bone.channelmask & 64:
                        data += struct.pack(
                            "<H",
                            int(
                                round(
                                    (quat.w - bone.channeloffsets[6])
                                    / bone.channelscales[6]
                                )
                            ),
                        )
                if bone.channelmask & 128:
                    data += struct.pack(
                        "<H",
                        int(
                            round(
                                (scale.x - bone.channeloffsets[7])
                                / bone.channelscales[7]
                            )
                        ),
                    )
                if bone.channelmask & 256:
                    data += struct.pack(
                        "<H",
                        int(
                            round(
                                (scale.y - bone.channeloffsets[8])
                                / bone.channelscales[8]
                            )
                        ),
                    )
                if bone.channelmask & 512:
                    data += struct.pack(
                        "<H",
                        int(
                            round(
                                (scale.z - bone.channeloffsets[9])
                                / bone.channelscales[9]
                            )
                        ),
                    )
        return data

    def frameBoundsData(self, bones, meshes, frame, invbase):
        bbmin = bbmax = None
        xyradius = 0.0
        radius = 0.0
        transforms = []
        for i, bone in enumerate(bones):
            loc, quat, scale, mat = frame[i]
            if bone.parent:
                mat = transforms[bone.parent.index] @ mat
            transforms.append(mat)
        for i, mat in enumerate(transforms):
            transforms[i] = mat @ invbase[i]
        for mesh in meshes:
            for v in mesh.verts:
                pos = mathutils.Vector((0.0, 0.0, 0.0))
                for weight, bone in v.weights:
                    if weight > 0:
                        pos += (transforms[bone] @ v.coord) * (weight / 255.0)
                if bbmin:
                    bbmin.x = min(bbmin.x, pos.x)
                    bbmin.y = min(bbmin.y, pos.y)
                    bbmin.z = min(bbmin.z, pos.z)
                    bbmax.x = max(bbmax.x, pos.x)
                    bbmax.y = max(bbmax.y, pos.y)
                    bbmax.z = max(bbmax.z, pos.z)
                else:
                    bbmin = pos.copy()
                    bbmax = pos.copy()
                pradius = pos.x * pos.x + pos.y * pos.y
                if pradius > xyradius:
                    xyradius = pradius
                pradius += pos.z * pos.z
                if pradius > radius:
                    radius = pradius
        if bbmin:
            xyradius = math.sqrt(xyradius)
            radius = math.sqrt(radius)
        else:
            bbmin = bbmax = mathutils.Vector((0.0, 0.0, 0.0))
        return IQM_BOUNDS.pack(
            bbmin.x, bbmin.y, bbmin.z, bbmax.x, bbmax.y, bbmax.z, xyradius, radius
        )

    def boundsData(self, bones, meshes):
        invbase = []
        for bone in bones:
            invbase.append(bone.matrix.inverted_safe())
        data = b""
        for i, frame in enumerate(self.frames):
            print("Calculating bounding box for %s:%d" % (self.name, i))
            data += self.frameBoundsData(bones, meshes, frame, invbase)
        return data


class IQMFile:
    def __init__(self):
        self.textoffsets = {}
        self.textdata = b""
        self.meshes = []
        self.meshdata = []
        self.numverts = 0
        self.numtris = 0
        self.joints = []
        self.jointdata = []
        self.numframes = 0
        self.framesize = 0
        self.anims = []
        self.posedata = []
        self.animdata = []
        self.framedata = []
        self.vertdata = []

    def addText(self, str):
        if not self.textdata:
            self.textdata += b"\x00"
            self.textoffsets[""] = 0
        try:
            return self.textoffsets[str]
        except:
            offset = len(self.textdata)
            self.textoffsets[str] = offset
            self.textdata += bytes(str, encoding="utf8") + b"\x00"
            return offset

    def addJoints(self, bones):
        for bone in bones:
            self.joints.append(bone)
            if self.meshes:
                self.jointdata.append(bone.jointData(self))

    def addMeshes(self, meshes):
        self.meshes += meshes
        for mesh in meshes:
            mesh.firstvert = self.numverts
            mesh.firsttri = self.numtris
            self.meshdata.append(mesh.meshData(self))
            self.numverts += len(mesh.verts)
            self.numtris += len(mesh.tris)

    def addAnims(self, anims):
        self.anims += anims
        for anim in anims:
            anim.firstframe = self.numframes
            self.animdata.append(anim.animData(self))
            self.numframes += len(anim.frames)

    def calcFrameSize(self):
        for anim in self.anims:
            anim.calcFrameLimits(self.joints)
        self.framesize = 0
        for joint in self.joints:
            self.framesize += joint.calcChannelMask()
        for joint in self.joints:
            if self.anims:
                self.posedata.append(joint.poseData(self))
        print("Exporting %d frames of size %d" % (self.numframes, self.framesize))

    def writeVerts(self, file, offset):
        if self.numverts <= 0:
            return

        file.write(IQM_VERTEXARRAY.pack(IQM_POSITION, 0, IQM_FLOAT, 3, offset))
        offset += self.numverts * struct.calcsize("<3f")
        file.write(IQM_VERTEXARRAY.pack(IQM_TEXCOORD, 0, IQM_FLOAT, 2, offset))
        offset += self.numverts * struct.calcsize("<2f")
        file.write(IQM_VERTEXARRAY.pack(IQM_NORMAL, 0, IQM_FLOAT, 3, offset))
        offset += self.numverts * struct.calcsize("<3f")
        file.write(IQM_VERTEXARRAY.pack(IQM_TANGENT, 0, IQM_FLOAT, 4, offset))
        offset += self.numverts * struct.calcsize("<4f")
        if self.joints:
            file.write(IQM_VERTEXARRAY.pack(IQM_BLENDINDEXES, 0, IQM_UBYTE, 4, offset))
            offset += self.numverts * struct.calcsize("<4B")
            file.write(IQM_VERTEXARRAY.pack(IQM_BLENDWEIGHTS, 0, IQM_UBYTE, 4, offset))
            offset += self.numverts * struct.calcsize("<4B")
        hascolors = any(mesh.verts and mesh.verts[0].color for mesh in self.meshes)
        if hascolors:
            file.write(IQM_VERTEXARRAY.pack(IQM_COLOR, 0, IQM_UBYTE, 4, offset))
            offset += self.numverts * struct.calcsize("<4B")

        for mesh in self.meshes:
            for v in mesh.verts:
                file.write(struct.pack("<3f", *v.coord))
        for mesh in self.meshes:
            for v in mesh.verts:
                file.write(struct.pack("<2f", *v.uv))
        for mesh in self.meshes:
            for v in mesh.verts:
                file.write(struct.pack("<3f", *v.normal))
        for mesh in self.meshes:
            for v in mesh.verts:
                file.write(
                    struct.pack(
                        "<4f", v.tangent.x, v.tangent.y, v.tangent.z, v.bitangent
                    )
                )
        if self.joints:
            for mesh in self.meshes:
                for v in mesh.verts:
                    file.write(
                        struct.pack(
                            "<4B",
                            v.weights[0][1],
                            v.weights[1][1],
                            v.weights[2][1],
                            v.weights[3][1],
                        )
                    )
            for mesh in self.meshes:
                for v in mesh.verts:
                    file.write(
                        struct.pack(
                            "<4B",
                            v.weights[0][0],
                            v.weights[1][0],
                            v.weights[2][0],
                            v.weights[3][0],
                        )
                    )
        if hascolors:
            for mesh in self.meshes:
                for v in mesh.verts:
                    if v.color:
                        file.write(
                            struct.pack(
                                "<4B", v.color[0], v.color[1], v.color[2], v.color[3]
                            )
                        )
                    else:
                        file.write(struct.pack("<4B", 0, 0, 0, 255))

    def calcNeighbors(self):
        edges = {}
        for mesh in self.meshes:
            for i, (v0, v1, v2) in enumerate(mesh.tris):
                e0 = v0.neighborKey(v1)
                e1 = v1.neighborKey(v2)
                e2 = v2.neighborKey(v0)
                tri = mesh.firsttri + i
                try:
                    edges[e0].append(tri)
                except:
                    edges[e0] = [tri]
                try:
                    edges[e1].append(tri)
                except:
                    edges[e1] = [tri]
                try:
                    edges[e2].append(tri)
                except:
                    edges[e2] = [tri]
        neighbors = []
        for mesh in self.meshes:
            for i, (v0, v1, v2) in enumerate(mesh.tris):
                e0 = edges[v0.neighborKey(v1)]
                e1 = edges[v1.neighborKey(v2)]
                e2 = edges[v2.neighborKey(v0)]
                tri = mesh.firsttri + i
                match0 = match1 = match2 = -1
                if len(e0) == 2:
                    match0 = e0[e0.index(tri) ^ 1]
                if len(e1) == 2:
                    match1 = e1[e1.index(tri) ^ 1]
                if len(e2) == 2:
                    match2 = e2[e2.index(tri) ^ 1]
                neighbors.append((match0, match1, match2))
        self.neighbors = neighbors

    def writeTris(self, file):
        for mesh in self.meshes:
            for v0, v1, v2 in mesh.tris:
                file.write(
                    struct.pack(
                        "<3I",
                        v0.index + mesh.firstvert,
                        v1.index + mesh.firstvert,
                        v2.index + mesh.firstvert,
                    )
                )
        for n0, n1, n2 in self.neighbors:
            if n0 < 0:
                n0 = 0xFFFFFFFF
            if n1 < 0:
                n1 = 0xFFFFFFFF
            if n2 < 0:
                n2 = 0xFFFFFFFF
            file.write(struct.pack("<3I", n0, n1, n2))

    def export(self, file, usebbox=True):
        self.filesize = IQM_HEADER.size
        if self.textdata:
            while len(self.textdata) % 4:
                self.textdata += b"\x00"
            ofs_text = self.filesize
            self.filesize += len(self.textdata)
        else:
            ofs_text = 0
        if self.meshdata:
            ofs_meshes = self.filesize
            self.filesize += len(self.meshdata) * IQM_MESH.size
        else:
            ofs_meshes = 0
        if self.numverts > 0:
            ofs_vertexarrays = self.filesize
            num_vertexarrays = 4
            if self.joints:
                num_vertexarrays += 2
            hascolors = any(mesh.verts and mesh.verts[0].color for mesh in self.meshes)
            if hascolors:
                num_vertexarrays += 1
            self.filesize += num_vertexarrays * IQM_VERTEXARRAY.size
            ofs_vdata = self.filesize
            self.filesize += self.numverts * struct.calcsize("<3f2f3f4f")
            if self.joints:
                self.filesize += self.numverts * struct.calcsize("<4B4B")
            if hascolors:
                self.filesize += self.numverts * struct.calcsize("<4B")
        else:
            ofs_vertexarrays = 0
            num_vertexarrays = 0
            ofs_vdata = 0
        if self.numtris > 0:
            ofs_triangles = self.filesize
            self.filesize += self.numtris * IQM_TRIANGLE.size
            ofs_neighbors = self.filesize
            self.filesize += self.numtris * IQM_TRIANGLE.size
        else:
            ofs_triangles = 0
            ofs_neighbors = 0
        if self.jointdata:
            ofs_joints = self.filesize
            self.filesize += len(self.jointdata) * IQM_JOINT.size
        else:
            ofs_joints = 0
        if self.posedata:
            ofs_poses = self.filesize
            self.filesize += len(self.posedata) * IQM_POSE.size
        else:
            ofs_poses = 0
        if self.animdata:
            ofs_anims = self.filesize
            self.filesize += len(self.animdata) * IQM_ANIMATION.size
        else:
            ofs_anims = 0
        falign = 0
        if self.framesize * self.numframes > 0:
            ofs_frames = self.filesize
            self.filesize += self.framesize * self.numframes * struct.calcsize("<H")
            falign = (4 - (self.filesize % 4)) % 4
            self.filesize += falign
        else:
            ofs_frames = 0
        if usebbox and self.numverts > 0 and self.numframes > 0:
            ofs_bounds = self.filesize
            self.filesize += self.numframes * IQM_BOUNDS.size
        else:
            ofs_bounds = 0

        file.write(
            IQM_HEADER.pack(
                "INTERQUAKEMODEL".encode("ascii"),
                2,
                self.filesize,
                0,
                len(self.textdata),
                ofs_text,
                len(self.meshdata),
                ofs_meshes,
                num_vertexarrays,
                self.numverts,
                ofs_vertexarrays,
                self.numtris,
                ofs_triangles,
                ofs_neighbors,
                len(self.jointdata),
                ofs_joints,
                len(self.posedata),
                ofs_poses,
                len(self.animdata),
                ofs_anims,
                self.numframes,
                self.framesize,
                ofs_frames,
                ofs_bounds,
                0,
                0,
                0,
                0,
            )
        )
        file.write(self.textdata)
        for mesh in self.meshdata:
            file.write(IQM_MESH.pack(*mesh))
        self.writeVerts(file, ofs_vdata)
        self.writeTris(file)
        for joint in self.jointdata:
            file.write(IQM_JOINT.pack(*joint))
        for pose in self.posedata:
            file.write(IQM_POSE.pack(*pose))
        for anim in self.animdata:
            file.write(IQM_ANIMATION.pack(*anim))
        for anim in self.anims:
            file.write(anim.frameData(self.joints))
        file.write(b"\x00" * falign)
        if usebbox and self.numverts > 0 and self.numframes > 0:
            for anim in self.anims:
                file.write(anim.boundsData(self.joints, self.meshes))


def findArmature(context):
    armature = None
    for obj in context.selected_objects:
        if obj.type == "ARMATURE":
            armature = obj
            break
    if not armature:
        for obj in context.selected_objects:
            if obj.type == "MESH":
                armature = obj.find_armature()
                if armature:
                    break
    return armature


def poseArmature(context, armature, pose):
    if armature:
        armature.data.pose_position = pose
        armature.data.update_tag()
        context.scene.frame_set(context.scene.frame_current)


def derigifyBones(context, armature, scale):
    data = armature.data

    defnames = []
    orgbones = {}
    defbones = {}
    org2defs = {}
    def2org = {}
    defparent = {}
    defchildren = {}
    for bone in data.bones.values():
        if bone.name.startswith("ORG-"):
            orgbones[bone.name[4:]] = bone
            org2defs[bone.name[4:]] = []
        elif bone.name.startswith("DEF-"):
            defnames.append(bone.name[4:])
            defbones[bone.name[4:]] = bone
            defchildren[bone.name[4:]] = []
    for name, bone in defbones.items():
        orgname = name
        orgbone = orgbones.get(orgname)
        splitname = -1
        if not orgbone:
            splitname = name.rfind(".")
            suffix = ""
            if splitname >= 0 and name[splitname + 1 :] in ["l", "r", "L", "R"]:
                suffix = name[splitname:]
                splitname = name.rfind(".", 0, splitname)
            if splitname >= 0 and name[splitname + 1 : splitname + 2].isdigit():
                orgname = name[:splitname] + suffix
                orgbone = orgbones.get(orgname)
        org2defs[orgname].append(name)
        def2org[name] = orgname
    for defs in org2defs.values():
        defs.sort()
    for name in defnames:
        bone = defbones[name]
        orgname = def2org[name]
        orgbone = orgbones.get(orgname)
        defs = org2defs[orgname]
        if orgbone:
            i = defs.index(name)
            if i == 0:
                orgparent = orgbone.parent
                if orgparent and orgparent.name.startswith("ORG-"):
                    orgpname = orgparent.name[4:]
                    defparent[name] = org2defs[orgpname][-1]
            else:
                defparent[name] = defs[i - 1]
        if name in defparent:
            defchildren[defparent[name]].append(name)

    bones = {}
    worldmatrix = armature.matrix_world
    worklist = [bone for bone in defnames if bone not in defparent]
    for index, bname in enumerate(worklist):
        bone = defbones[bname]
        bonematrix = worldmatrix @ bone.matrix_local
        if scale != 1.0:
            bonematrix.translation *= scale
        bones[bone.name] = Bone(
            bname,
            bone.name,
            index,
            bname in defparent and bones.get(defbones[defparent[bname]].name),
            bonematrix,
        )
        worklist.extend(defchildren[bname])
    print("De-rigified %d bones" % len(worklist))
    return bones


def collectBones(context, armature, scale):
    data = armature.data
    bones = {}
    worldmatrix = armature.matrix_world
    worklist = [bone for bone in data.bones.values() if not bone.parent]
    for index, bone in enumerate(worklist):
        bonematrix = worldmatrix @ bone.matrix_local
        if scale != 1.0:
            bonematrix.translation *= scale
        bones[bone.name] = Bone(
            bone.name,
            bone.name,
            index,
            bone.parent and bones.get(bone.parent.name),
            bonematrix,
        )
        for child in bone.children:
            if child not in worklist:
                worklist.append(child)
    print("Collected %d bones" % len(worklist))
    return bones


def collectAnim(
    context, armature, scale, bones, action, startframe=None, endframe=None, capture=None
):
    if startframe is None or endframe is None:
        startframe, endframe = action.frame_range
        startframe = int(startframe)
        endframe = int(endframe)
    print('Exporting action "%s" frames %d-%d' % (action.name, startframe, endframe))
    scene = context.scene
    worldmatrix = armature.matrix_world
    if capture:
        # A partial action must not inherit unkeyed transforms from the previous pose.
        armature.animation_data_create().action = None
        armature.animation_data.use_nla = False
        armature.data.pose_position = 'POSE'
        for bone in armature.pose.bones:
            bone.matrix_basis = mathutils.Matrix.Identity(4)
    armature.animation_data_create().action = action
    if capture:
        slots = [s for s in getattr(action,'slots',[]) if s.target_id_type=='OBJECT']
        if len(slots)>1:
            slots = compatible(action,armature,'OBJECT')
        if len(slots)==1:
            armature.animation_data.action_slot = slots[0]
        elif getattr(action,'slots',[]):
            raise ValueError(f"{action.name}: ambiguous armature binding")
        capture.begin(action)
    outdata = []
    for time in range(startframe, endframe + 1):
        scene.frame_set(time)
        if capture:
            capture.sample(context)
        pose = armature.pose
        outframe = []
        for bone in bones:
            posematrix = pose.bones[bone.origname].matrix
            if bone.parent:
                posematrix = (
                    pose.bones[bone.parent.origname].matrix.inverted_safe() @ posematrix
                )
            else:
                posematrix = worldmatrix @ posematrix
            if scale != 1.0:
                posematrix.translation *= scale
            loc = posematrix.to_translation()
            quat = posematrix.to_3x3().inverted_safe().transposed().to_quaternion()
            quat.normalize()
            if quat.w > 0:
                quat.negate()
            pscale = posematrix.to_scale()
            pscale.x = round(pscale.x * 0x10000) / 0x10000
            pscale.y = round(pscale.y * 0x10000) / 0x10000
            pscale.z = round(pscale.z * 0x10000) / 0x10000
            outframe.append((loc, quat, pscale, posematrix))
        outdata.append(outframe)
    return outdata


def collectAnims(context, armature, scale, bones, animspecs, capture=None):
    if capture:
        armature.animation_data_create()
    if not armature.animation_data:
        print("Armature has no animation data")
        return []
    actions = bpy.data.actions
    animspecs = [spec.strip() for spec in animspecs.split(",")]
    anims = []
    scene = context.scene
    oldaction = armature.animation_data.action
    oldframe = scene.frame_current
    for animspec in animspecs:
        animspec = [arg.strip() for arg in animspec.split(":")]
        animname = animspec[0]
        if animname not in actions:
            print('Action "%s" not found in current armature' % animname)
            continue
        def option(index, parse, default, label):
            if index >= len(animspec) or not animspec[index]:
                return default
            try:
                return parse(animspec[index])
            except ValueError as exc:
                if capture:
                    raise ValueError(f"{animname}: invalid {label} {animspec[index]!r}") from exc
                return default

        startframe = option(1, int, None, "start frame")
        endframe = option(2, int, None, "end frame")
        fps = option(3, float, float(scene.render.fps), "fps")
        if capture:
            first, last = actions[animname].frame_range
            if startframe is None:
                startframe = int(first)
            if endframe is None:
                endframe = int(last)
            bounds = scene.bl_rna.functions['frame_set'].parameters['frame']
            if not bounds.hard_min <= startframe <= endframe <= bounds.hard_max:
                raise ValueError(f"{animname}: invalid or reversed frame range {startframe}..{endframe}")
            # IQM stores a single-precision rate. Reject underflow and overflow before sampling.
            if not 0 < fps <= 3.4028234663852886e38 or struct.unpack('<f',struct.pack('<f',fps))[0] == 0:
                raise ValueError(f"{animname}: invalid fps {fps}")
            if any(a.name == animname for a in anims):
                raise ValueError(f"{animname}: duplicate clip")
        try:
            flags = int(animspec[4])
        except:
            flags = 0
        framedata = collectAnim(
            context, armature, scale, bones, actions[animname], startframe, endframe, capture
        )
        anims.append(Animation(animname, framedata, fps, flags))
    armature.animation_data.action = oldaction
    scene.frame_set(oldframe)
    return anims


def collectMeshes(
    context,
    bones,
    scale,
    matfun,
    useskel=True,
    usecol=False,
    usemods=False,
    filetype="IQM",
    namedmaterialmeshes=False, copies=None,
):
    vertwarn = []
    objs = [o for o in context.selected_objects if not copies or o not in copies.values()]
    meshes = []
    for obj in objs:
        if obj.type == "MESH":
            dg = context.evaluated_depsgraph_get()
            source = copies.get(obj,obj) if copies else obj
            data = (
                source.evaluated_get(dg).to_mesh(
                    preserve_all_data_layers=True, depsgraph=dg
                )
                if usemods
                else source.original.to_mesh(preserve_all_data_layers=True, depsgraph=dg)
            )
            if not data.polygons:
                continue
            coordmatrix = obj.matrix_world
            normalmatrix = coordmatrix.inverted_safe().transposed()
            if scale != 1.0:
                coordmatrix = mathutils.Matrix.Scale(scale, 4) @ coordmatrix
            materials = {}
            matnames = {}
            groups = obj.vertex_groups
            # Avoid a per-corner RNA lookup over the entire UV attribute.
            uv_values = None
            if data.uv_layers.active:
                from array import array
                uv_values = array('f',[0]) * (2*len(data.loops))
                data.uv_layers.active.data.foreach_get("uv",uv_values)
            colors = None
            alpha = None
            if usecol:
                if data.vertex_colors.active:
                    if data.vertex_colors.active.name.startswith("alpha"):
                        alpha = data.vertex_colors.active.data
                    else:
                        colors = data.vertex_colors.active.data
                for layer in data.vertex_colors:
                    if layer.name.startswith("alpha"):
                        if not alpha:
                            alpha = layer.data
                    elif not colors:
                        colors = layer.data
            if data.materials:
                for idx, mat in enumerate(data.materials):
                    if not mat:
                        continue

                    matprefix = mat.name or ""
                    matimage = ""
                    if mat.node_tree:
                        for n in mat.node_tree.nodes:
                            if n.type == "TEX_IMAGE" and n.image:
                                matimage = os.path.basename(n.image.filepath)
                                break
                    matnames[idx] = matfun(matprefix, matimage)
            # Coplanar faces may acquire distinct normals across a sharp edge at unit weight.
            sharp_vertices = set()
            if copies and obj in copies:
                sharp_vertices = {v for edge in data.edges if edge.use_edge_sharp for v in edge.vertices}
            for face in data.polygons:
                if len(face.vertices) < 3:
                    continue

                if all(
                    [
                        data.vertices[i].co == data.vertices[face.vertices[0]].co
                        for i in face.vertices[1:]
                    ]
                ):
                    continue

                matindex = face.material_index
                try:
                    mesh = materials[obj.name, matindex]
                except:
                    matname = matnames.get(matindex, "")
                    if namedmaterialmeshes and matname:
                        newmeshname = f"{obj.name}_{matname}"
                    else:
                        newmeshname = obj.name
                    mesh = Mesh(newmeshname, matname, data.vertices, obj, coordmatrix)
                    materials[obj.name, matindex] = mesh

                verts = mesh.verts
                vertmap = mesh.vertmap
                faceverts = []
                for loopidx in face.loop_indices:
                    loop = data.loops[loopidx]
                    v = data.vertices[loop.vertex_index]
                    vertco = coordmatrix @ v.co

                    if not face.use_smooth:
                        vertno = mathutils.Vector(face.normal)
                    else:
                        vertno = mathutils.Vector(loop.normal)
                    vertno = normalmatrix @ vertno
                    vertno.normalize()

                    # flip V axis of texture space
                    if uv_values is not None:
                        vertuv = mathutils.Vector((uv_values[loopidx*2], 1.0 - uv_values[loopidx*2+1]))
                    else:
                        vertuv = mathutils.Vector((0.0, 0.0))

                    if colors:
                        vertcol = colors[loopidx].color
                        vertcol = (
                            int(round(vertcol[0] * 255.0)),
                            int(round(vertcol[1] * 255.0)),
                            int(round(vertcol[2] * 255.0)),
                            255,
                        )
                    else:
                        vertcol = None

                    if alpha:
                        vertalpha = alpha[loopidx].color
                        if vertcol:
                            vertcol = (
                                vertcol[0],
                                vertcol[1],
                                vertcol[2],
                                int(round(vertalpha[0] * 255.0)),
                            )
                        else:
                            vertcol = (255, 255, 255, int(round(vertalpha[0] * 255.0)))

                    vertweights = []
                    if useskel:
                        for g in v.groups:
                            try:
                                vertweights.append(
                                    (g.weight, bones[groups[g.group].name].index)
                                )
                            except:
                                if (groups[g.group].name, mesh.name) not in vertwarn:
                                    vertwarn.append((groups[g.group].name, mesh.name))
                                    print(
                                        "Vertex depends on non-existent bone: %s in mesh: %s"
                                        % (groups[g.group].name, mesh.name)
                                    )

                    if not face.use_smooth:
                        vertindex = len(verts)
                        vertkey = Vertex(
                            vertindex,
                            v.index,
                            vertco,
                            vertno,
                            vertuv,
                            vertweights,
                            vertcol,
                        )
                        vertkey.corner = loopidx
                        if filetype == "IQM":
                            vertkey.normalizeWeights()
                        mesh.verts.append(vertkey)
                        faceverts.append(vertkey)
                        continue

                    vertkey = Vertex(
                        v.index, v.index, vertco, vertno, vertuv, vertweights, vertcol
                    )
                    vertkey.corner = loopidx
                    if filetype == "IQM":
                        vertkey.normalizeWeights()
                    vertkey.corners = [loopidx]
                    if v.index in sharp_vertices:
                        verts.append(vertkey)
                        faceverts.append(vertkey)
                    elif not verts[v.index]:
                        verts[v.index] = vertkey
                        faceverts.append(vertkey)
                    elif verts[v.index] == vertkey:
                        verts[v.index].corners.append(loopidx)
                        faceverts.append(verts[v.index])
                    else:
                        try:
                            vertindex = vertmap[vertkey]
                            verts[vertindex].corners.append(loopidx)
                            faceverts.append(verts[vertindex])
                        except:
                            vertindex = len(verts)
                            vertmap[vertkey] = vertindex
                            verts.append(vertkey)
                            faceverts.append(vertkey)

                # Quake winding is reversed
                for i in range(2, len(faceverts)):
                    mesh.tris.append((faceverts[0], faceverts[i], faceverts[i - 1]))
            # Export materials in the order of their assigned index
            for i in range(len(matnames)):
                mesh = materials.get((obj.name, i))
                if mesh:
                    meshes.append(mesh)

    for mesh in meshes:
        mesh.optimize()
        if filetype == "IQM":
            mesh.calcTangents()
        print(
            "%s %s: generated %d triangles" % (mesh.name, mesh.material, len(mesh.tris))
        )

    return meshes


def morph_key_blocks_for_mesh(mesh):
    obj = mesh.source_obj
    if obj is None or obj.data is None or obj.data.shape_keys is None:
        return []
    key_blocks = obj.data.shape_keys.key_blocks
    return [key for key in key_blocks if key.name != "Basis"]


STABLE_MANUAL_MODIFIERS = {
    'ARMATURE', 'SOLIDIFY', 'SUBSURF', 'MASK', 'MIRROR',
    'WEIGHTED_NORMAL', 'SMOOTH', 'CORRECTIVE_SMOOTH',
}


def exportMorphIntermediates(context, filename, meshes, copies=None, mods=True):
    import numpy as np
    copies = copies or {}
    print(f"0 required automatic controls, {MAX_MORPHS} manual slots available")

    # Inventory every source manual name before pruning zero targets.
    inventory = []
    locations = {}
    for mesh in meshes:
        for key in morph_key_blocks_for_mesh(mesh):
            if key.name not in inventory:
                inventory.append(key.name)
            obj = mesh.source_obj
            if obj is not None and obj in copies:
                pair = (obj, key.name)
                locations.setdefault(key.name, [])
                if pair not in locations[key.name]:
                    locations[key.name].append(pair)

    if not inventory:
        print("No morph targets found; no raw morph files generated")
        return

    # Cache neutral evaluated geometry and projected vertex/corner maps.
    neutral = {}
    projected = {}
    for i, m in enumerate(meshes):
        if m.source_obj not in copies or m.coordmatrix is None:
            continue
        obj = copies[m.source_obj]
        if obj not in neutral:
            neutral[obj] = snapshot(context, obj, mods)
        pos, norm, _ = neutral[obj]
        v = np.array([x.source_vertex_index for x in m.verts])
        c = np.array([x.corner for x in m.verts])
        matrix = np.array(m.coordmatrix)
        base = pos[v] @ matrix[:3, :3].T + matrix[:3, 3]
        if not np.allclose(base, np.array([tuple(x.coord) for x in m.verts]), rtol=0, atol=.0001):
            raise ValueError(f"{obj.name}: neutral geometry mismatch")
        duplicates = [(x.corner, other) for x in m.verts
                      for other in getattr(x, "corners", ())[1:]]
        projected[i] = v, c, matrix, np.asarray(duplicates, dtype=np.int32).reshape(-1, 2)

    morphs_by_name = {}
    packed = []
    for name in sorted(inventory):
        control = {"name": name, "targets": []}
        morphs_by_name[name] = control
        for original, key_name in sorted(locations.get(name, [])):
            obj = copies.get(original)
            if obj is None or obj not in neutral:
                continue
            key = obj.data.shape_keys.key_blocks[key_name]
            key.value = 1
            unit_mesh = snapshot(context, obj, mods)
            stable = all(m.type in STABLE_MANUAL_MODIFIERS
                         for m in obj.modifiers if m.show_viewport)
            pos, norm = align_geometry(original.name, neutral[obj], unit_mesh, stable)
            key.value = 0
            base, bn, _ = neutral[obj]
            for i, m in enumerate(meshes):
                if m.source_obj != original or m.coordmatrix is None or i not in projected:
                    continue
                v, c, matrix, duplicates = projected[i]
                if len(duplicates) and not np.allclose(norm[duplicates[:, 0]], norm[duplicates[:, 1]],
                                                      atol=1e-6, rtol=0):
                    raise ValueError(f"{original.name} {name} mesh {i}: divergent corner normals, mark the seam sharp")
                delta = ((pos[v] - base[v]) @ matrix[:3, :3].T).astype('<f4')
                nm = np.linalg.inv(matrix[:3, :3])

                def unit(a):
                    b = a[c] @ nm
                    return b / np.maximum(np.linalg.norm(b, axis=1, keepdims=True), 1e-20)

                dn = (unit(norm) - unit(bn)).astype('<f4')
                if not np.isfinite(delta).all() or not np.isfinite(dn).all():
                    raise ValueError(f"{original.name} {name}: nonfinite geometry")
                has_position = bool((delta != 0).any())
                has_normal = bool((dn != 0).any())
                if not has_position and not has_normal:
                    continue
                target = {
                    "mesh_index": i,
                    "source_mesh_name": m.name,
                    "source_primitive_index": 0,
                    "vertex_count": len(m.verts),
                    "has_normal_deltas": has_normal,
                    "position_offset_f32": len(packed),
                    "normal_offset_f32": 0,
                }
                packed.extend(float(x) for x in delta.flat)
                if has_normal:
                    target["normal_offset_f32"] = len(packed)
                    packed.extend(float(x) for x in dn.flat)
                control["targets"].append(target)

    output_dir = os.path.dirname(filename)
    json_path = os.path.join(output_dir, "morphs.json")
    bin_path = os.path.join(output_dir, "morphs.bin")

    morphs = sorted(morphs_by_name.values(), key=lambda morph: morph["name"])
    metadata = {
        "version": 1,
        "source": os.path.basename(filename),
        "binary": "morphs.bin",
        "morphs": morphs,
    }

    with open(json_path, "w", encoding="utf-8") as file:
        json.dump(metadata, file, indent=2)
        file.write("\n")
    with open(bin_path, "wb") as file:
        file.write(struct.pack("<%df" % len(packed), *packed))

    target_count = sum(len(morph["targets"]) for morph in morphs)
    print("Saved raw morph intermediates to %s and %s" % (json_path, bin_path))
    print(
        "Exported %d logical morphs across %d mesh targets"
        % (len(morphs), target_count)
    )
    empty = [morph["name"] for morph in morphs if not morph["targets"]]
    if empty:
        print("Empty manual keys:", ", ".join(empty))


def exportIQE(file, meshes, bones, anims):
    file.write("# Inter-Quake Export\n\n")

    for bone in bones:
        if bone.parent:
            parent = bone.parent.index
        else:
            parent = -1
        file.write('joint "%s" %d\n' % (bone.name, parent))
        if meshes:
            pos = bone.localmatrix.to_translation()
            orient = bone.localmatrix.to_quaternion()
            orient.normalize()
            if orient.w > 0:
                orient.negate()
            scale = bone.localmatrix.to_scale()
            scale.x = round(scale.x * 0x10000) / 0x10000
            scale.y = round(scale.y * 0x10000) / 0x10000
            scale.z = round(scale.z * 0x10000) / 0x10000
            if scale.x == 1.0 and scale.y == 1.0 and scale.z == 1.0:
                file.write(
                    "\tpq %.8f %.8f %.8f %.8f %.8f %.8f %.8f\n"
                    % (pos.x, pos.y, pos.z, orient.x, orient.y, orient.z, orient.w)
                )
            else:
                file.write(
                    "\tpq %.8f %.8f %.8f %.8f %.8f %.8f %.8f %.8f %.8f %.8f\n"
                    % (
                        pos.x,
                        pos.y,
                        pos.z,
                        orient.x,
                        orient.y,
                        orient.z,
                        orient.w,
                        scale.x,
                        scale.y,
                        scale.z,
                    )
                )

    hascolors = any(mesh.verts and mesh.verts[0].color for mesh in meshes)
    for mesh in meshes:
        file.write('\nmesh "%s"\n\tmaterial "%s"\n\n' % (mesh.name, mesh.material))
        for v in mesh.verts:
            file.write(
                "vp %.8f %.8f %.8f\n\tvt %.8f %.8f\n\tvn %.8f %.8f %.8f\n"
                % (
                    v.coord.x,
                    v.coord.y,
                    v.coord.z,
                    v.uv.x,
                    v.uv.y,
                    v.normal.x,
                    v.normal.y,
                    v.normal.z,
                )
            )
            if bones:
                weights = "\tvb"
                for weight in v.weights:
                    weights += " %d %.8f" % (weight[1], weight[0])
                file.write(weights + "\n")
            if hascolors:
                if v.color:
                    file.write(
                        "\tvc %.8f %.8f %.8f %.8f\n"
                        % (
                            v.color[0] / 255.0,
                            v.color[1] / 255.0,
                            v.color[2] / 255.0,
                            v.color[3] / 255.0,
                        )
                    )
                else:
                    file.write("\tvc 0 0 0 1\n")
        file.write("\n")
        for v0, v1, v2 in mesh.tris:
            file.write("fm %d %d %d\n" % (v0.index, v1.index, v2.index))

    for anim in anims:
        file.write('\nanimation "%s"\n\tframerate %.8f\n' % (anim.name, anim.fps))
        if anim.flags & IQM_LOOP:
            file.write("\tloop\n")
        for frame in anim.frames:
            file.write("\nframe\n")
            for pos, orient, scale, mat in frame:
                if scale.x == 1.0 and scale.y == 1.0 and scale.z == 1.0:
                    file.write(
                        "pq %.8f %.8f %.8f %.8f %.8f %.8f %.8f\n"
                        % (pos.x, pos.y, pos.z, orient.x, orient.y, orient.z, orient.w)
                    )
                else:
                    file.write(
                        "pq %.8f %.8f %.8f %.8f %.8f %.8f %.8f %.8f %.8f %.8f\n"
                        % (
                            pos.x,
                            pos.y,
                            pos.z,
                            orient.x,
                            orient.y,
                            orient.z,
                            orient.w,
                            scale.x,
                            scale.y,
                            scale.z,
                        )
                    )

    file.write("\n")


def member(pair):
    return dict(object=pair[0], key=pair[1])


def slot_curves(action, slot):
    if slot is None:
        return list(action.fcurves)
    return [f for layer in action.layers for strip in layer.strips
            if hasattr(strip, "channelbag") and (bag := strip.channelbag(slot))
            for f in bag.fcurves]


def assign(owner, action, slot):
    data = owner.animation_data_create()
    data.action = action
    # Blender can auto-select a slot when assigning the action, even if none was bound.
    if hasattr(data, "action_slot") and data.action_slot != slot:
        data.action_slot = slot


def compatible(action, owner, kind):
    slots = [s for s in getattr(action, "slots", []) if s.target_id_type == kind]
    assigned = getattr(owner.animation_data, "action_slot", None)
    return [s for s in slots if s == assigned or s.name_display == owner.name
            or (hasattr(s,"users") and owner in s.users())]


def linked_groups(required, roots, samples):
    groups = []
    for pair in sorted(required):
        for group in groups:
            if roots[group[0]] != roots[pair]:
                continue
            if all(max(row)-min(row) <= .0001 for row in
                   zip(*(samples[k] for k in group+[pair]))):
                group.append(pair)
                break
        else:
            groups.append([pair])
    if len(groups) > MAX_MORPHS:
        labels = [g[0] for g in groups]
        raise ValueError(
            f"More than {MAX_MORPHS} automatic controls ({len(groups)}): "
            + ", ".join(map(str, labels)))
    return groups


class ManualCapture:
    """Shape-key state used only to clone meshes with provenance for manual export."""

    def __init__(self, objects):
        self.owners = {o.name: o.data.shape_keys for o in objects
                       if o.type == 'MESH' and o.data.shape_keys}
        self.keys = {(o, k.name): k for o, owner in self.owners.items()
                     for k in list(owner.key_blocks)[1:]}
        self.bindings = {}
        self.required = set()
        self.samples = {}
        self.clips = []
        self.roots = {}


class Capture:
    def __init__(self, objects, specs):
        self.owners = {o.name:o.data.shape_keys for o in objects
                       if o.type == 'MESH' and o.data.shape_keys}
        self.keys = {(o,k.name):k for o,owner in self.owners.items()
                     for k in list(owner.key_blocks)[1:]}
        self.paths = {(self.owners[o], k.path_from_id("value")):(o,name)
                      for (o,name),k in self.keys.items()}
        if len(self.paths) != len(self.keys):
            raise ValueError("Shared shape-key datablocks require single-user copies before export")
        self.drivers = {}
        self.bindings = {}
        self.required = set()
        self.clips = []
        for o,owner in self.owners.items():
            if owner.animation_data:
                for curve in owner.animation_data.drivers:
                    if (owner,curve.data_path) in self.paths:
                        pair = self.paths[owner,curve.data_path]
                        self.drivers[pair] = curve
                        self.required.add(pair)
                    elif curve.data_path.startswith('key_blocks[') and curve.data_path.endswith('.value'):
                        raise ValueError(f"{o}: unknown driver {curve.data_path}")
        for spec in (specs or "").split(","):
            name = spec.split(":")[0].strip()
            if not name:
                continue
            action = bpy.data.actions.get(name)
            if not action:
                raise ValueError(f"Missing action {name}")
            unused = {s for s in getattr(action,'slots',[]) if s.target_id_type == 'KEY'}
            prefix = name + ' | Keys | '
            for companion in bpy.data.actions:
                if companion.name.startswith(prefix) and companion.name[len(prefix):] not in self.owners:
                    raise ValueError(f"{name}: missing owner for {companion.name}")
            for o,owner in self.owners.items():
                candidates = [(action,s) for s in compatible(action,owner,'KEY')]
                if any(slot not in unused for _,slot in candidates):
                    raise ValueError(f"{name} {o}: slot belongs to multiple owners {candidates}")
                unused.difference_update(s for _,s in candidates)
                other = bpy.data.actions.get(f"{name} | Keys | {o}")
                if other:
                    slots = list(getattr(other,'slots',[]))
                    matches = [s for s in slots if s.target_id_type == 'KEY']
                    if slots and len(matches) != 1:
                        raise ValueError(f"{name} {o}: incompatible companion {other.name} {matches}")
                    slot = matches[0] if matches else None
                    if slot is not None:
                        users = set(slot.users()) if hasattr(slot, "users") else set()
                        users.update(key for key in bpy.data.shape_keys
                                     if getattr(key.animation_data, "action_slot", None) == slot)
                        conflicts = sorted(key.name for key in users if key != owner)
                        if conflicts:
                            raise ValueError(f"{name} {o}: companion {other.name} slot "
                                             f"{slot.identifier} assigned to {conflicts}")
                    candidates.append((other,slot))
                if len(candidates) > 1:
                    raise ValueError(f"{name} {o}: conflicting key actions {candidates}")
                if candidates:
                    curves = slot_curves(*candidates[0])
                    if not curves:
                        raise ValueError(f"{name} {o}: empty binding {candidates}")
                    for f in curves:
                        pair = self.paths.get((owner,f.data_path))
                        if not pair or f.array_index or pair in self.drivers:
                            raise ValueError(f"{name} {o}: invalid binding {f.data_path}")
                        self.required.add(pair)
                    self.bindings[name,o] = candidates[0]
            if unused:
                raise ValueError(f"{name}: unattached KEY slots {unused}")
        if self.required and not specs:
            raise ValueError(f"Select skeletal clips for {sorted(self.required)}")
        for p in self.required:
            if self.keys[p].mute or not self.owners[p[0]].use_relative:
                raise ValueError(f"{p}: enable the required relative key before export")
        self.samples = {p:[] for p in self.required}
        self.roots = {p:self.root(p,set()) for p in self.required}

    def root(self, pair, seen):
        if pair in seen:
            raise ValueError(f"Driver cycle at {pair}")
        roots = set()
        curve = self.drivers.get(pair)
        if curve:
            for var in curve.driver.variables:
                for t in var.targets:
                    if t.id is None:
                        raise ValueError(f"{pair}: missing driver input")
                    child = self.paths.get((t.id,t.data_path))
                    if child:
                        roots.update(self.root(child,seen|{pair}))
                    else:
                        if t.data_path:
                            t.id.path_resolve(t.data_path)
                        if t.bone_target and t.bone_target not in t.id.pose.bones:
                            raise ValueError(f"{pair}: unknown bone {t.bone_target}")
                        roots.add((var.type,t.id,t.data_path,t.bone_target,t.transform_type,
                                   t.transform_space,t.rotation_mode))
        return frozenset(roots or {pair})

    def begin(self, action):
        self.clips.append(len(next(iter(self.samples.values()))))
        for o,owner in self.owners.items():
            if owner.animation_data:
                owner.animation_data.use_nla = False
                owner.animation_data.action = None
            for pair,key in self.keys.items():
                if pair[0] == o and pair not in self.drivers:
                    key.value = 0
            if (action.name,o) in self.bindings:
                assign(owner,*self.bindings[action.name,o])

    def sample(self, context):
        dg = context.evaluated_depsgraph_get()
        for pair in self.required:
            curve = self.drivers.get(pair)
            if curve and (curve.mute or not curve.is_valid or not curve.driver.is_valid):
                raise ValueError(f"Invalid driver {pair}")
            value = self.owners[pair[0]].evaluated_get(dg).key_blocks[pair[1]].value
            if not 0 <= value <= 1:
                raise ValueError(f"{pair}: invalid sample {value}")
            self.samples[pair].append(struct.unpack("<f",struct.pack("<f",value))[0])


@contextmanager
def isolated(context, capture, rig):
    scene = context.scene
    frame = scene.frame_current, scene.frame_subframe
    state = []
    copies = {}
    values = [(k,k.value) for k in capture.keys.values()]
    pose = rig.data.pose_position if rig else None
    transforms = [(b,attr,tuple(getattr(b,attr))) for b in rig.pose.bones
                  for attr in ("location","scale","rotation_euler","rotation_quaternion","rotation_axis_angle")] if rig else []
    for owner in list(capture.owners.values()) + ([rig] if rig else []):
        ad = owner.animation_data
        state.append((owner, None if not ad else (ad.action,getattr(ad,'action_slot',None),ad.use_nla)))
    try:
        for obj in context.selected_objects:
            if obj.name in capture.owners:
                clone = obj.copy()
                clone.data = obj.data.copy()
                copies[obj] = clone
                if clone.data.shape_keys.animation_data:
                    clone.data.shape_keys.animation_data_clear()
                from array import array
                for domain in ('POINT','CORNER'):
                    attr = clone.data.attributes.new('sugoi_'+domain,'INT',domain)
                    attr.data.foreach_set('value',array('i',range(1,len(attr.data)+1)))
                clone.show_only_shape_key = False
                for k in list(clone.data.shape_keys.key_blocks)[1:]:
                    k.value = 0
                context.scene.collection.objects.link(clone)
                clone.select_set(False)
        yield copies
    finally:
        for clone in copies.values():
            data = clone.data
            bpy.data.objects.remove(clone,do_unlink=True)
            bpy.data.meshes.remove(data)
        for owner,old in state:
            if old is None:
                owner.animation_data_clear()
            else:
                assign(owner,old[0],old[1])
                owner.animation_data.use_nla = old[2]
        for bone,attr,value in transforms:
            setattr(bone,attr,value)
        for k,v in values:
            k.value = v
        if rig:
            rig.data.pose_position = pose
        scene.frame_set(frame[0],subframe=frame[1])


def snapshot(context, obj, mods):
    import numpy as np
    context.view_layer.update()
    evaluated = obj.evaluated_get(context.evaluated_depsgraph_get())
    data = evaluated.data if mods else evaluated.to_mesh() if not obj.modifiers else None
    if data is None:
        raise ValueError(f"{obj.name}: enable modifiers for animated export")
    coords = np.empty((len(data.vertices),3),dtype=np.float32)
    normals = np.empty((len(data.loops),3),dtype=np.float32)
    indices = np.empty(len(data.loops),dtype=np.int32)
    materials = np.empty(len(data.polygons),dtype=np.int32)
    data.vertices.foreach_get('co',coords.ravel())
    data.loops.foreach_get('normal',normals.ravel())
    data.loops.foreach_get('vertex_index',indices)
    data.polygons.foreach_get('material_index',materials)
    ids = []
    for domain in ('POINT','CORNER'):
        attr = data.attributes.get('sugoi_'+domain)
        if not attr:
            raise ValueError(f"{obj.name}: missing {domain} provenance")
        identity = np.empty(len(attr.data),dtype=np.int32)
        attr.data.foreach_get('value',identity)
        ids.append(identity)
    # A stable vertex count cannot prove corner winding, UV or skin correspondence.
    starts = np.empty(len(data.polygons),dtype=np.int32)
    data.polygons.foreach_get("loop_start",starts)
    successor = np.arange(1,len(indices)+1)
    successor[starts-1] = np.roll(starts,1)
    faces = np.repeat(materials,np.diff(np.append(starts,len(indices))))
    uv = np.zeros((len(indices),2),dtype=np.float32)
    if data.uv_layers.active:
        data.uv_layers.active.data.foreach_get("uv",uv.ravel())
    weights = [tuple((g.group,g.weight) for g in vertex.groups) for vertex in data.vertices]
    if not mods:
        evaluated.to_mesh_clear()
    return coords,normals,(indices,materials,*ids,successor,faces,uv,weights)


def align_geometry(name, base, unit, stable):
    import numpy as np
    pos,norm,(indices,materials,points,corners,*extra) = unit
    bpos,bnorm,(bi,bm,bp,bc,*reference) = base
    if bpos.shape!=pos.shape or bnorm.shape!=norm.shape or not np.array_equal(materials,bm):
        raise ValueError(f"{name}: changed evaluated topology")

    def permutation(a,b):
        if stable and np.array_equal(a,b):
            return np.arange(len(a))
        order = np.argsort(b)
        if len(np.unique(b))!=len(b) or not np.array_equal(b[order],np.sort(a)):
            raise ValueError(f"{name}: ambiguous generated identities")
        return order[np.argsort(np.argsort(a))]

    v,c = permutation(bp,points),permutation(bc,corners)
    if not np.array_equal(v[bi],indices[c]):
        raise ValueError(f"{name}: lost corner correspondence")
    if reference:
        successor,faces,uv,weights = extra
        bs,bf,bu,bw = reference
        if not np.array_equal(c[bs],successor[c]) or not np.array_equal(bf,faces[c]):
            raise ValueError(f"{name}: changed winding or material split")
        if not np.array_equal(bu,uv[c]) or any(bw[i]!=weights[j] for i,j in enumerate(v)):
            raise ValueError(f"{name}: changed UV seam or bone assignments")
    return pos[v],norm[c]


def animated_intermediates(context, path, meshes, anims, cap, copies, mods, rig):
    import numpy as np
    if not anims:
        raise ValueError("Animated morphs require skeletal clips")
    poseArmature(context,rig,'REST')
    groups = linked_groups(cap.required,cap.roots,cap.samples)
    automatic = len(groups)
    print(f"{automatic} required automatic controls, {MAX_MORPHS-automatic} manual slots available")
    # Keep every optional manual candidate, including empty ones, for selection
    # downstream; excess never prunes the source inventory.
    groups.extend([p] for p in sorted(cap.keys.keys()-cap.required))
    labels = [g[0][1] for g in groups]
    controls, packed, names = [], [], set()
    neutral = {}
    projected = {}
    for i,m in enumerate(meshes):
        if m.source_obj not in copies:
            continue
        obj = copies[m.source_obj]
        if obj not in neutral:
            neutral[obj] = snapshot(context,obj,mods)
        pos,norm,_ = neutral[obj]
        v = np.array([x.source_vertex_index for x in m.verts])
        c = np.array([x.corner for x in m.verts])
        matrix = np.array(m.coordmatrix)
        base = pos[v] @ matrix[:3,:3].T + matrix[:3,3]
        if not np.allclose(base,np.array([tuple(x.coord) for x in m.verts]),rtol=0,atol=.0001):
            raise ValueError(f"{obj.name}: neutral geometry mismatch")
        duplicates = [(x.corner, other) for x in m.verts
                      for other in getattr(x, "corners", ())[1:]]
        projected[i] = v,c,matrix,np.asarray(duplicates,dtype=np.int32).reshape(-1,2)
    for gi, group in enumerate(groups):
        label = group[0][1]
        if labels.count(label)>1:
            label = " | ".join(group[0])
        if label in names:
            raise ValueError(f"Ambiguous control {label}")
        names.add(label)
        control = dict(name=label,members=list(map(member,group)),targets=[],
                       owner='Clip' if gi<automatic else 'Manual',geometry_coverage=[])
        controls.append(control)
        for o in sorted({p[0] for p in group}):
            original = bpy.data.objects[o]
            obj = copies[original]
            if obj not in neutral:
                if gi < automatic:
                    raise ValueError(f"{label}: no exported geometry for {o}")
                continue
            keys = [obj.data.shape_keys.key_blocks[k] for name,k in group if name==o]
            for key in keys:
                key.value = 1
            unit_mesh = snapshot(context,obj,mods)
            stable = all(m.type in {'ARMATURE','SOLIDIFY','SUBSURF','MASK','MIRROR','WEIGHTED_NORMAL','SMOOTH','CORRECTIVE_SMOOTH'} for m in obj.modifiers if m.show_viewport)
            pos,norm = align_geometry(o,neutral[obj],unit_mesh,stable)
            for key in keys:
                key.value = 0
            base,bn,bt = neutral[obj]

            affected = []
            for i,m in enumerate(meshes):
                if m.source_obj != original:
                    continue
                v,c,matrix,duplicates = projected[i]
                if len(duplicates) and not np.allclose(norm[duplicates[:,0]], norm[duplicates[:,1]],
                                                      atol=1e-6, rtol=0):
                    raise ValueError(f"{o} {label} mesh {i}: divergent corner normals, mark the seam sharp")
                delta = ((pos[v]-base[v]) @ matrix[:3,:3].T).astype('<f4')
                nm = np.linalg.inv(matrix[:3,:3])
                def unit(a):
                    b = a[c] @ nm
                    return b/np.maximum(np.linalg.norm(b,axis=1,keepdims=True),1e-20)
                dn = (unit(norm)-unit(bn)).astype('<f4')
                if not np.isfinite(delta).all() or not np.isfinite(dn).all():
                    raise ValueError(f"{o} {label}: nonfinite geometry")
                has_position = bool((delta != 0).any())
                has_normal = bool((dn != 0).any())
                if has_position or has_normal:
                    coverage = dict(object=o,mesh_index=i,vertex_count=len(v))
                    # Hash evaluated little-endian blocks before assigning any packed offsets.
                    evidence = dict(coverage, position_sha256=hashlib.sha256(delta.tobytes()).hexdigest())
                    if has_normal:
                        evidence["normal_sha256"] = hashlib.sha256(dn.tobytes()).hexdigest()
                    control['geometry_coverage'].append(evidence)
                    affected.append((coverage,delta,dn))
            if not affected and gi<automatic:
                raise ValueError(f"{label}: missing geometry for {o}")
            for coverage,delta,dn in affected:
                has_normal = bool((dn != 0).any())
                target = dict(coverage,position_offset_f32=len(packed),has_normal_deltas=has_normal,
                              normal_offset_f32=0,source_mesh_name=meshes[coverage['mesh_index']].name)
                packed.extend(float(x) for x in delta.flat)
                if has_normal:
                    target['normal_offset_f32'] = len(packed)
                    packed.extend(float(x) for x in dn.flat)
                control['targets'].append(target)
        print(control['owner'],label,group,"" if control['targets'] else "(empty)")
    clips = []
    for index,a in enumerate(anims):
        count = len(a.frames)
        tracks = []
        for pair in sorted(cap.required):
            tracks.append(dict(member=member(pair),offset_f32=len(packed),count=count))
            start = cap.clips[index]
            packed.extend(cap.samples[pair][start:start+count])
        clips.append(dict(index=index,name=a.name,first_frame=a.firstframe,frame_count=count,
                          fps=struct.unpack('<f',struct.pack('<f',a.fps))[0],tracks=tracks))
    binary = struct.pack(f"<{len(packed)}f",*packed)
    doc = dict(version=2,source=path.name,binary="morphs.bin",morphs=controls,clips=clips,
               vertex_count=sum(len(m.verts) for m in meshes),required_members=list(map(member,sorted(cap.required))),
               iqm_sha256=hashlib.sha256(path.read_bytes()).hexdigest(),data_sha256=hashlib.sha256(binary).hexdigest())
    path.with_name('morphs.bin').write_bytes(binary)
    path.with_name('morphs.json').write_text(json.dumps(doc,indent=2),encoding='utf8')


def exportIQM(context, filename, usemesh=True, usemods=False, useskel=True,
              usebbox=True, usecol=False, scale=1.0, animspecs=None,
              matfun=lambda prefix,image:image, derigify=False, boneorder=None,
              namedmaterialmeshes=False, exportmorphs=True):
    dest = Path(filename)
    capture = None
    manual = None
    rig = findArmature(context)
    if usemesh and exportmorphs and dest.suffix.lower()=='.iqm':
        capture = Capture(context.selected_objects,animspecs)
        if capture.required:
            if not rig or not useskel or not animspecs:
                raise ValueError("Select an armature and skeletal clips for animated morphs")
        else:
            manual = ManualCapture(context.selected_objects)
            capture = None
    state = capture or manual
    with tempfile.TemporaryDirectory(dir=dest.parent) as temp:
        stage = Path(temp)/dest.name
        with (isolated(context,state,rig) if state and state.owners else nullcontext({})) as copies:
            if not usemods:
                for clone in copies.values():
                    clone.modifiers.clear()
            _export(context,str(stage),usemesh,usemods,useskel,usebbox,usecol,scale,
                    animspecs,matfun,derigify,boneorder,namedmaterialmeshes,exportmorphs,capture,copies)
        if not stage.exists():
            raise ValueError(f"{dest}: export failed")
        previous = {}
        try:
            for source in [stage,stage.with_name('morphs.bin'),stage.with_name('morphs.json')]:
                if source.exists():
                    output = dest.parent/source.name
                    previous[output] = output.read_bytes() if output.exists() else None
                    os.replace(source,output)
        except BaseException:
            for path,old in previous.items():
                if old is None:
                    path.unlink(missing_ok=True)
                else:
                    path.write_bytes(old)
            raise


def _export(
    context,
    filename,
    usemesh=True,
    usemods=False,
    useskel=True,
    usebbox=True,
    usecol=False,
    scale=1.0,
    animspecs=None,
    matfun=(lambda prefix, image: image),
    derigify=False,
    boneorder=None,
    namedmaterialmeshes=False,
    exportmorphs=True, capture=None, copies=None,
):
    armature = findArmature(context)
    if useskel and not armature:
        print("No armature selected")
        return

    if filename.lower().endswith(".iqm"):
        filetype = "IQM"
    elif filename.lower().endswith(".iqe"):
        filetype = "IQE"
    else:
        print("Unknown file type: %s" % filename)
        return

    if useskel:
        if derigify:
            bones = derigifyBones(context, armature, scale)
        else:
            bones = collectBones(context, armature, scale)
    else:
        bones = {}

    if boneorder:
        try:
            f = open(
                bpy_extras.io_utils.path_reference(
                    boneorder,
                    os.path.dirname(bpy.data.filepath),
                    os.path.dirname(filename),
                ),
                "r",
                encoding="utf-8",
            )
            names = [line.strip() for line in f.readlines()]
            f.close()
            names = [
                name for name in names if name in [bone.name for bone in bones.values()]
            ]
            if len(names) != len(bones):
                print(
                    "Bone order (%d) does not match skeleton (%d)"
                    % (len(names), len(bones))
                )
                return
            print("Reordering bones")
            for bone in bones.values():
                bone.index = names.index(bone.name)
        except:
            print("Failed opening bone order: %s" % boneorder)
            return

    if armature:
        oldpose = armature.data.pose_position
        poseArmature(context, armature, "REST")

    bonelist = sorted(bones.values(), key=lambda bone: bone.index)
    if usemesh:
        meshes = collectMeshes(
            context,
            bones,
            scale,
            matfun,
            useskel,
            usecol,
            usemods,
            filetype,
            namedmaterialmeshes, copies,
        )
    else:
        meshes = []

    if armature:
        poseArmature(context, armature, oldpose)

    if useskel and animspecs:
        anims = collectAnims(context, armature, scale, bonelist, animspecs, capture)
    else:
        anims = []

    if filetype == "IQM":
        iqm = IQMFile()
        iqm.addMeshes(meshes)
        iqm.addJoints(bonelist)
        iqm.addAnims(anims)
        iqm.calcFrameSize()
        iqm.calcNeighbors()

    if filename:
        try:
            if filetype == "IQM":
                file = open(filename, "wb")
            else:
                file = open(filename, "w")
        except:
            print("Failed writing to %s" % (filename))
            return
        if filetype == "IQM":
            iqm.export(file, usebbox)
        elif filetype == "IQE":
            exportIQE(file, meshes, bonelist, anims)
        file.close()
        print("Saved %s file to %s" % (filetype, filename))
        if filetype == "IQM" and exportmorphs:
            if capture:
                animated_intermediates(context,Path(filename),meshes,anims,capture,copies,usemods,armature)
            else:
                exportMorphIntermediates(context, Path(filename), meshes, copies, usemods)
    else:
        print("No %s file was generated" % (filetype))


class ExportIQM(bpy.types.Operator, bpy_extras.io_utils.ExportHelper):
    """Export an Inter-Quake Model IQM or IQE file"""

    bl_idname = "export.iqm"
    bl_label = "Export IQM + Raw Morphs"
    filename_ext = ".iqm"
    animspec: bpy.props.StringProperty(
        name="Animations", description="Animations to export", maxlen=1024, default=""
    )
    usemesh: bpy.props.BoolProperty(
        name="Meshes", description="Generate meshes", default=True
    )
    usemods: bpy.props.BoolProperty(
        name="Modifiers", description="Apply modifiers", default=True
    )
    useskel: bpy.props.BoolProperty(
        name="Skeleton", description="Generate skeleton", default=True
    )
    usebbox: bpy.props.BoolProperty(
        name="Bounding boxes", description="Generate bounding boxes", default=True
    )
    usecol: bpy.props.BoolProperty(
        name="Vertex colors", description="Export vertex colors", default=False
    )
    usescale: bpy.props.FloatProperty(
        name="Scale",
        description="Scale of exported model",
        default=1.0,
        min=0.0,
        step=50,
        precision=2,
    )
    # usetrans: bpy.props.FloatVectorProperty(name="Translate", description="Translate position of exported model", step=50, precision=2, size=3)
    matfmt: bpy.props.EnumProperty(
        name="Materials",
        description="Material name format",
        items=[
            ("m+i-e", "material+image-ext", ""),
            ("m", "material", ""),
            ("i", "image", ""),
        ],
        default="m+i-e",
    )
    derigify: bpy.props.BoolProperty(
        name="De-rigify",
        description="Export only deformation bones from rigify",
        default=False,
    )
    namedmaterialmeshes: bpy.props.BoolProperty(
        name="Named material meshes",
        description="Append material names to individual exported mesh objects, for meshes with multiple materials",
        default=False,
    )
    exportmorphs: bpy.props.BoolProperty(
        name="Morph intermediates",
        description="Export scratch morphs.json and morphs.bin next to the IQM for conversion by morphs_to_sugoi.py",
        default=True,
    )
    boneorder: bpy.props.StringProperty(
        name="Bone order",
        description="Override ordering of bones",
        subtype="FILE_NAME",
        default="",
    )

    def execute(self, context):
        if self.properties.matfmt == "m+i-e":
            matfun = lambda prefix, image: prefix + os.path.splitext(image)[0]
        elif self.properties.matfmt == "m":
            matfun = lambda prefix, image: prefix
        else:
            matfun = lambda prefix, image: image
        try:
            exportIQM(
                context,
                self.properties.filepath,
                self.properties.usemesh,
                self.properties.usemods,
                self.properties.useskel,
                self.properties.usebbox,
                self.properties.usecol,
                self.properties.usescale,
                self.properties.animspec,
                matfun,
                self.properties.derigify,
                self.properties.boneorder,
                self.properties.namedmaterialmeshes,
                self.properties.exportmorphs,
            )
        except Exception as exc:
            self.report({'ERROR'}, str(exc))
            return {'CANCELLED'}
        return {"FINISHED"}

    def check(self, context):
        filepath = bpy.path.ensure_ext(self.filepath, ".iqm")
        filepathalt = bpy.path.ensure_ext(self.filepath, ".iqe")
        if filepath != self.filepath and filepathalt != self.filepath:
            self.filepath = filepath
            return True
        return False


def menu_func(self, context):
    self.layout.operator(
        ExportIQM.bl_idname, text="Inter-Quake Model + Raw Morphs (.iqm, .iqe)"
    )


def register():
    bpy.utils.register_class(ExportIQM)
    bpy.types.TOPBAR_MT_file_export.append(menu_func)


def unregister():
    bpy.utils.unregister_class(ExportIQM)
    bpy.types.TOPBAR_MT_file_export.remove(menu_func)


if __name__ == "__main__":
    register()
